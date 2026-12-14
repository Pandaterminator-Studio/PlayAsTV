using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PlayAsTV;

/// <summary>
/// Fenêtre sans bordure. Le WebView2 occupe tout le cadre ; le journal et la sonde se superposent sur F12.
/// </summary>
internal sealed class MainForm : Form
{
    private const string ScriptSonde = """
        (function () {
          if (!window.__sondeManette) {
            window.__sondeManette = { vu: false, id: '', deconnecte: false, derniers: {} };
            try {
              window.addEventListener('gamepadconnected', function (e) {
                window.__sondeManette.vu = true;
                window.__sondeManette.id = e.gamepad ? e.gamepad.id : '';
              });
              window.addEventListener('gamepaddisconnected', function () {
                window.__sondeManette.deconnecte = true;
              });
            } catch (e) { }
          }
          return {
            hasFocus: (function () { try { return document.hasFocus(); } catch (e) { return null; } })(),
            manetteEvt: window.__sondeManette,
            userAgent: navigator.userAgent,
            platform: navigator.platform,
            maxTouchPoints: navigator.maxTouchPoints,
            screenWidth: screen.width,
            screenHeight: screen.height,
            devicePixelRatio: window.devicePixelRatio,
            brands: navigator.userAgentData ? navigator.userAgentData.brands : null,
            mobile: navigator.userAgentData ? navigator.userAgentData.mobile : null,
            uaPlatform: navigator.userAgentData ? navigator.userAgentData.platform : null,
            gamepads: (function () {
              try {
                var gs = navigator.getGamepads ? navigator.getGamepads() : [];
                var out = [];
                var derniers = window.__sondeManette.derniers || (window.__sondeManette.derniers = {});
                for (var i = 0; i < gs.length; i++) {
                  var g = gs[i];
                  if (!g) continue;
                  var presse = -1;
                  for (var b = 0; b < g.buttons.length; b++) {
                    if (g.buttons[b] && g.buttons[b].pressed) { presse = b; break; }
                  }
                  if (presse >= 0) derniers[g.index] = presse;
                  var dernier = Object.prototype.hasOwnProperty.call(derniers, g.index) ? derniers[g.index] : -1;
                  out.push({ index: g.index, id: g.id, mapping: g.mapping, connected: g.connected, axes: g.axes.length, buttons: g.buttons.length, boutonPresse: presse, dernierBouton: dernier });
                }
                return out;
              } catch (e) { return null; }
            })()
          };
        })()
        """;

    // Sélection / menu contextuel / zoom navigateur neutralisés ; curseur système laissé visible.
    private const string ScriptInterface = """
        (function () {
          function poser() {
            if (document.getElementById("__interfaceXtv")) return;
            var cible = document.head || document.documentElement;
            if (!cible) return;
            var s = document.createElement("style");
            s.id = "__interfaceXtv";
            s.textContent = "*{-webkit-user-select:none !important;user-select:none !important;}";
            cible.appendChild(s);
          }
          poser();
          document.addEventListener("DOMContentLoaded", poser);
          window.addEventListener("contextmenu", function (e) { e.preventDefault(); }, true);
          window.addEventListener("selectstart", function (e) { e.preventDefault(); }, true);
          window.addEventListener("wheel", function (e) {
            if (e.ctrlKey) { e.preventDefault(); }
          }, { capture: true, passive: false });
          window.addEventListener("keydown", function (e) {
            if (e.ctrlKey && (e.key === "+" || e.key === "-" || e.key === "=" ||
                e.code === "NumpadAdd" || e.code === "NumpadSubtract")) {
              e.preventDefault();
            }
          }, true);
        })()
        """;

    private readonly ConfigurationClient _configuration;
    private readonly WebView2 _navigateur;
    private readonly Panel _panneau;
    private readonly TextBox _zone;
    private readonly TextBox _zoneSonde;
    private readonly System.Windows.Forms.Timer _rafraichissement;
    private readonly System.Windows.Forms.Timer _sonde;
    private readonly ObservateurRequetes _observateur;
    private readonly TextBox _zoneEchec;
    private readonly Label _indicateurSession;
    private readonly Panel _barreFlux;
    private readonly Label _verdictFlux;
    private readonly Button _lectureADistance;
    private readonly TextBox _zoneDiag;
    private readonly FluxDiagnostic _fluxDiagnostic = new();
    private readonly CollecteDiagnostic _collecte;
    private CoreWebView2Environment? _environnement;
    private CoreWebView2? _coeur;
    private bool _enregistrementCookiesDemande;
    private ReleveJs? _dernierReleve;
    private bool _sondeEnCours;
    private bool _sondeJournalisee;
    private string? _derniereErreurSonde;
    private bool _surDomaineAuth;
    private bool _sessionEnCours;
    private bool? _sessionDetectee;
    private int _popupsOuvertes;
    private int _dernierHttpPrincipal;
    private readonly Dictionary<Keys, long> _dernieresTouches = new();
    private bool _modeCapture;

    public MainForm(ConfigurationClient configuration)
    {
        _configuration = configuration;
        _observateur = new ObservateurRequetes(configuration);
        _collecte = new CollecteDiagnostic(configuration, _fluxDiagnostic);
        _observateur.QuandTokenFourni(_collecte.NoterTokenFourni);
        _collecte.Ouvrir();

        Text = "PlayAsTV";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.Black;
        KeyPreview = true;
        Bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
        WindowState = FormWindowState.Maximized;

        Cursor = Cursors.Default;
        _navigateur = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Black,
            AllowExternalDrop = false,
            Cursor = Cursors.Default
        };
        // Le contrôle WebView2 avale les touches. OnKeyDown les renvoie quand même à l'hôte.
        _navigateur.KeyDown += (_, e) =>
        {
            try
            {
                if (ToucheNeutralisee(e.KeyData))
                {
                    e.Handled = true;
                    return;
                }
                if (TraiterTouche(e.KeyCode))
                    e.Handled = true;
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Touche du navigateur");
            }
        };

        var etiquette = new Label
        {
            Dock = DockStyle.Top,
            Height = 28,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            ForeColor = Color.FromArgb(186, 186, 186),
            BackColor = Color.FromArgb(42, 42, 42),
            Font = new Font("Segoe UI", 9f),
            AutoEllipsis = true,
            Text = "F2 game — F6 library — F7 launch — F8 mark error — F11 screenshot mode — F12 panel — " + Path.GetFileName(_configuration.Chemin)
        };

        _zoneSonde = new TextBox
        {
            Dock = DockStyle.Top,
            Height = 280,
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            MaxLength = 0,
            TabStop = false,
            Font = new Font("Consolas", 9f),
            BackColor = Color.FromArgb(28, 32, 28),
            ForeColor = Color.FromArgb(210, 230, 210),
            Text = "JS probe: waiting for page."
        };

        _zoneEchec = new TextBox
        {
            Dock = DockStyle.Top,
            Height = 180,
            Visible = false,
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            MaxLength = 0,
            TabStop = false,
            Font = new Font("Segoe UI", 11f),
            BackColor = Color.FromArgb(48, 18, 18),
            ForeColor = Color.FromArgb(255, 228, 220),
            Text = ""
        };

        var exporter = new Button
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(48, 48, 48),
            ForeColor = Color.FromArgb(230, 230, 230),
            Text = "Export report",
            TabStop = false
        };
        exporter.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
        exporter.Click += (_, _) => ExporterRapport();

        var purger = new Button
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(72, 40, 32),
            ForeColor = Color.FromArgb(255, 220, 200),
            Text = "Clear cookies",
            TabStop = false
        };
        purger.FlatAppearance.BorderColor = Color.FromArgb(120, 70, 56);
        purger.Click += async (_, _) =>
        {
            try
            {
                await PurgerCookiesAsync();
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Purge des cookies");
            }
        };

        var capturer = new Button
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(48, 48, 48),
            ForeColor = Color.FromArgb(255, 196, 196),
            Text = "Capture current page",
            TabStop = false
        };
        capturer.FlatAppearance.BorderColor = Color.FromArgb(120, 70, 70);
        capturer.Click += async (_, _) =>
        {
            try
            {
                await CapturerPageAsync();
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Capture de la page courante");
            }
        };

        var definirFiche = new Button
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(32, 48, 40),
            ForeColor = Color.FromArgb(210, 235, 210),
            Text = "Set current page as game page",
            TabStop = false
        };
        definirFiche.FlatAppearance.BorderColor = Color.FromArgb(70, 110, 80);
        definirFiche.Click += (_, _) =>
        {
            try
            {
                DefinirPageDuJeu();
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Enregistrement de la page du jeu");
            }
        };

        var definirBibliotheque = new Button
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(32, 48, 40),
            ForeColor = Color.FromArgb(210, 235, 210),
            Text = "Set current page as library page",
            TabStop = false
        };
        definirBibliotheque.FlatAppearance.BorderColor = Color.FromArgb(70, 110, 80);
        definirBibliotheque.Click += (_, _) =>
        {
            try
            {
                DefinirPageBibliotheque();
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Enregistrement de la page de bibliothèque");
            }
        };

        var copierUrl = new Button
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(48, 48, 48),
            ForeColor = Color.FromArgb(230, 230, 230),
            Text = "Copy current URL",
            TabStop = false
        };
        copierUrl.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
        copierUrl.Click += (_, _) =>
        {
            try
            {
                CopierUrlCourante();
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Copie de l'URL courante");
            }
        };

        _zone = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = ScrollBars.Both,
            BorderStyle = BorderStyle.None,
            MaxLength = 0,
            TabStop = false,
            Font = new Font("Consolas", 9f),
            BackColor = Color.FromArgb(18, 18, 18),
            ForeColor = Color.FromArgb(230, 230, 230)
        };

        _panneau = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 636,
            Visible = false,
            BackColor = Color.FromArgb(18, 18, 18),
            Cursor = Cursors.Default
        };
        // Le dernier contrôle ajouté est ancré en premier.
        _panneau.Controls.Add(_zone);
        _panneau.Controls.Add(capturer);
        _panneau.Controls.Add(copierUrl);
        _panneau.Controls.Add(definirFiche);
        _panneau.Controls.Add(definirBibliotheque);
        _panneau.Controls.Add(purger);
        _panneau.Controls.Add(exporter);
        _panneau.Controls.Add(_zoneSonde);
        _panneau.Controls.Add(_zoneEchec);
        _panneau.Controls.Add(etiquette);

        _indicateurSession = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 36,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 8, 0),
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            Text = "Xbox web session: none — no play.xbox.com / xboxlive.com cookies"
        };
        AppliquerIndicateur(false);

        _barreFlux = new Panel
        {
            Dock = DockStyle.Top,
            Height = 40
        };
        _verdictFlux = new Label
        {
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 8, 0),
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            Text = "Video stream: idle — launch a title (F7 / stream) to start the 90s probe",
            BackColor = Color.FromArgb(72, 56, 12),
            ForeColor = Color.FromArgb(255, 196, 64)
        };
        _lectureADistance = new Button
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(30, 60, 44),
            ForeColor = Color.White,
            Text = "Remote Play from your Xbox ↗",
            Visible = false
        };
        _lectureADistance.Click += (_, _) => Program.OuvrirLectureADistance();
        _barreFlux.Controls.Add(_verdictFlux);
        _barreFlux.Controls.Add(_lectureADistance);
        _fluxDiagnostic.Verdict += AppliquerVerdictFlux;

        _zoneDiag = new TextBox
        {
            Dock = DockStyle.Bottom,
            Height = 150,
            Visible = false,
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            MaxLength = 0,
            TabStop = false,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            BackColor = Color.FromArgb(64, 12, 12),
            ForeColor = Color.FromArgb(255, 72, 72)
        };

        Controls.Add(_navigateur);
        Controls.Add(_panneau);
        Controls.Add(_zoneDiag);
        Controls.Add(_indicateurSession);
        Controls.Add(_barreFlux);

        _rafraichissement = new System.Windows.Forms.Timer { Interval = 250 };
        _rafraichissement.Tick += RafraichirJournal;
        _rafraichissement.Start();

        _sonde = new System.Windows.Forms.Timer { Interval = 2000 };
        _sonde.Tick += SonderAsync;

        Shown += DemarrerAsync;
        FormClosing += EnregistrerCookiesAvantFermeture;
        SecuriteJournal.Signaux += AfficherDiagnostic;

        Journal.Ecrire("Démarrage de PlayAsTV.");
        Journal.Ecrire("Profil : " + _configuration.Chemin);
        Journal.Ecrire("spoof : " + (_configuration.Spoof ? "oui" : "non"));
        Journal.Ecrire("js_bridge : " + (_configuration.JsBridge ? "oui" : "non"));
        Journal.Ecrire("auto_retour : " + (_configuration.AutoRetour ? "oui" : "non"));
        Journal.Ecrire(_configuration.CookiesTiersAutorises
            ? "cookies tiers : autoriser"
            : "cookies tiers : blocage par défaut");
        Journal.Ecrire(_configuration.Spoof
            ? "UA effectif : " + _configuration.UserAgentEffectif
            : "UA : WebView2 par défaut, aucun forçage.");
        Journal.Ecrire("collect_mode : " + _configuration.CollectMode);
        Journal.Ecrire("headers_scope : " + _configuration.HeadersScope);
        Journal.Ecrire("Fichier de journal : " + Journal.Chemin);
        Journal.Ecrire("Journal des cibles AUTH/SAMSUNG : " + Journal.CheminCibles);
        Journal.Ecrire("Journal d'authentification : " + Journal.CheminAuth);
        Journal.Ecrire("Journal de session : " + Journal.CheminSession);
        Journal.Ecrire("Journal de flux : " + Journal.CheminFlux);
        Journal.Session("Démarrage");
        Journal.Session("Profil : " + _configuration.Chemin);
        Journal.Session(
            "spoof=" + (_configuration.Spoof ? "oui" : "non")
            + " auto_retour=" + (_configuration.AutoRetour ? "oui" : "non")
            + " cookies_tiers=" + (_configuration.CookiesTiersAutorises ? "autoriser" : "défaut"));
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        try
        {
            if (ToucheNeutralisee(keyData))
                return true;
            if (TraiterTouche(keyData))
                return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Traitement d'une touche");
            return true;
        }
    }

    /// <summary>F2, F6, F7, F8, F12 et Échap. Un doublon dans les 250 ms est ignoré.</summary>
    private bool TraiterTouche(Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
            case Keys.F2:
            case Keys.F6:
            case Keys.F7:
            case Keys.F8:
            case Keys.F11:
            case Keys.F12:
                break;
            default:
                return false;
        }

        var maintenant = Environment.TickCount64;
        if (_dernieresTouches.TryGetValue(keyData, out var precedente) && maintenant - precedente < 250)
            return true;
        _dernieresTouches[keyData] = maintenant;

        switch (keyData)
        {
            case Keys.Escape:
                Journal.Session("Touche Échap");
                Close();
                return true;
            case Keys.F2:
                Journal.Session("Touche F2");
                AllerALaPageDeJeu("F2");
                return true;
            case Keys.F6:
                Journal.Session("Touche F6");
                AllerALaBibliotheque();
                return true;
            case Keys.F7:
                Journal.Session("Touche F7");
                AllerAuLancement();
                return true;
            case Keys.F8:
                _ = MarquerErreurAsync();
                return true;
            case Keys.F11:
                Journal.Session("Touche F11");
                BasculerModeCapture();
                return true;
            case Keys.F12:
                Journal.Session("Touche F12");
                BasculerPanneau();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Ctrl+W, Ctrl+P, Ctrl+F, Ctrl+R et F5 : neutralisés (aucune action).</summary>
    private static bool ToucheNeutralisee(Keys keyData)
    {
        if (keyData == Keys.F5)
            return true;
        if ((keyData & Keys.Control) != Keys.Control)
            return false;
        var touche = keyData & Keys.KeyCode;
        return touche is Keys.W or Keys.P or Keys.F or Keys.R;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SecuriteJournal.Signaux -= AfficherDiagnostic;
        _fluxDiagnostic.Verdict -= AppliquerVerdictFlux;
        _fluxDiagnostic.Dispose();
        _rafraichissement.Stop();
        _rafraichissement.Dispose();
        _sonde.Stop();
        _sonde.Dispose();

        try
        {
            Journal.Session("Fermeture de l'application.");
            Journal.Ecrire("Fermeture de l'application.");
            Journal.Fermer();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        base.OnFormClosed(e);
    }

    private async void DemarrerAsync(object? sender, EventArgs e)
    {
        try
        {
            await InitialiserNavigateurAsync();
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Initialisation de WebView2");
            if (IsDisposed)
                return;

            var detail = ex is WebView2RuntimeNotFoundException
                ? "Microsoft Edge WebView2 runtime is not installed."
                : ex.Message;
            MessageBox.Show(
                detail,
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private async Task InitialiserNavigateurAsync()
    {
        var dossier = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PlayAsTV",
            "webview2");
        Directory.CreateDirectory(dossier);
        Journal.Ecrire("Dossier de données WebView2 : " + dossier);

        var options = new CoreWebView2EnvironmentOptions();
        var arguments = _configuration.ArgumentsNavigateur();
        if (arguments.Length > 0)
            options.AdditionalBrowserArguments = arguments;
        if (_configuration.CookiesTiersAutorises)
            options.EnableTrackingPrevention = false;
        Journal.Ecrire(arguments.Length == 0
            ? "Arguments navigateur : aucun."
            : "Arguments navigateur : " + arguments);

        _environnement = await CoreWebView2Environment.CreateAsync(null, dossier, options);
        await _navigateur.EnsureCoreWebView2Async(_environnement);

        var coeur = _navigateur.CoreWebView2
            ?? throw new InvalidOperationException("CoreWebView2 est introuvable après l'initialisation.");
        _coeur = coeur;

        Configurer(coeur);
        coeur.WebMessageReceived += (_, e) =>
        {
            try
            {
                _collecte.Recevoir(e.TryGetWebMessageAsString());
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Message de collecte");
            }
        };
        if (_configuration.JsBridge)
        {
            await coeur.AddScriptToExecuteOnDocumentCreatedAsync(PontTizen.Script);
            Journal.Ecrire("Pont Tizen enregistré.");
        }
        // Token fourni par le profil (chaîne vide = pas de remplacement).
        await coeur.AddScriptToExecuteOnDocumentCreatedAsync(
            "window.__xstsTokenFourni=" + System.Text.Json.JsonSerializer.Serialize(_configuration.XstsToken) + ";");
        await coeur.AddScriptToExecuteOnDocumentCreatedAsync(CollecteDiagnostic.Script);
        await coeur.AddScriptToExecuteOnDocumentCreatedAsync(ScriptInterface);
        _fluxDiagnostic.Attacher(coeur);
        _fluxDiagnostic.ReconnaitreFiche(EstPageDeJeu);
        JournalAuth.AttacherCadres(coeur, "principale");
        await _observateur.ActiverAsync(coeur);
        await PersistanceCookies.VerifierAuDemarrageAsync(coeur.CookieManager);

        if (_configuration.Spoof)
        {
            // Avant la première navigation : le script court avant tout script de la page.
            var injection = Spoof.Construire(_configuration);
            await coeur.AddScriptToExecuteOnDocumentCreatedAsync(injection);
            Journal.Ecrire("Injection d'environnement enregistrée.");
        }
        else
        {
            Journal.Ecrire("Injection d'environnement omise : spoof désactivé.");
        }

        var depart = PageDeDepart();
        Journal.Ecrire("Chargement de " + depart);
        coeur.Navigate(depart);
        _sonde.Start();
        _navigateur.Focus();
    }

    private void Configurer(CoreWebView2 coeur)
    {
        var reglages = coeur.Settings;
        if (_configuration.Spoof)
            reglages.UserAgent = _configuration.UserAgentEffectif;
        // F5 et F12 sont gérés par la fenêtre. On coupe les raccourcis du navigateur, dont les outils Edge.
        reglages.AreBrowserAcceleratorKeysEnabled = false;
        reglages.AreDevToolsEnabled = false;
        reglages.IsStatusBarEnabled = false;
        reglages.IsZoomControlEnabled = false;
        reglages.AreDefaultContextMenusEnabled = false;
        reglages.IsBuiltInErrorPageEnabled = true;

        coeur.ProcessFailed += (_, e) =>
            Journal.Ecrire($"ERREUR processus WebView2 : type={e.ProcessFailedKind}, raison={e.Reason}, code={e.ExitCode}.");

        coeur.NavigationStarting += (_, e) => GarderLeFlux(coeur, e);

        coeur.NavigationCompleted += async (_, e) =>
        {
            try
            {
                await DecrireNavigationAsync(coeur, e);
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Lecture du résultat de navigation");
            }
        };

        // La connexion OAuth s'ouvre dans une seconde fenêtre du même environnement.
        coeur.NewWindowRequested += (_, e) =>
        {
            try
            {
                e.Handled = true;
                if (string.IsNullOrWhiteSpace(e.Uri))
                {
                    Journal.Ecrire("Demande de fenêtre sans URL, ignorée.");
                    return;
                }

                _ = OuvrirPopupAsync(e.Uri, this);
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Ouverture d'une nouvelle fenêtre");
            }
        };

        coeur.PermissionRequested += (_, e) =>
        {
            try
            {
                // Pas de permission « plein écran » dans cette version du SDK : la fenêtre l'est déjà.
                // Autoplay évite le blocage du flux audio/vidéo au chargement.
                if (e.PermissionKind == CoreWebView2PermissionKind.Autoplay)
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    Journal.Ecrire($"Permission {e.PermissionKind} autorisée pour {e.Uri}.");
                }
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Demande de permission WebView2");
            }
        };
    }

    private async void EnregistrerCookiesAvantFermeture(object? sender, FormClosingEventArgs e)
    {
        if (_enregistrementCookiesDemande)
            return;

        if (_coeur is null)
        {
            _collecte.TerminerSansPage();
            return;
        }

        e.Cancel = true;
        _enregistrementCookiesDemande = true;
        try
        {
            await PersistanceCookies.EnregistrerArretAsync(_coeur.CookieManager);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Enregistrement des cookies avant fermeture");
        }

        try
        {
            await _collecte.TerminerAsync(_coeur);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Clôture du relevé de lancement");
        }

        Close();
    }

    private void GarderLeFlux(CoreWebView2 coeur, CoreWebView2NavigationStartingEventArgs e)
    {
        JournaliserSiXbox(e.Uri);
        if (_popupsOuvertes > 0)
        {
            Journal.Session("Navigation laissée, popup ouverte : " + e.Uri);
            Journal.Ecrire("Popup OAuth ouverte : la fenêtre principale ne renavigue pas.");
            if (EstLancement(e.Uri))
                _observateur.OuvrirSessionLancement();
            if (EstFlux(e.Uri))
                _fluxDiagnostic.Demarrer();
            return;
        }

        if (RetourApresAuthentification(coeur, e))
        {
            if (!e.Cancel && EstFlux(e.Uri))
                _fluxDiagnostic.Demarrer();
            if (!e.Cancel && EstLancement(e.Uri))
                _observateur.OuvrirSessionLancement();
            return;
        }

        if (EstFlux(e.Uri) || EstPageTechnique(e.Uri) || EstHoteAuthentification(e.Uri) || EstPageDeJeu(e.Uri) || EstBibliotheque(e.Uri) || EstLancement(e.Uri))
        {
            if (EstFlux(e.Uri))
                _fluxDiagnostic.Demarrer();
            if (EstLancement(e.Uri))
                _observateur.OuvrirSessionLancement();
            if (EstDomaineRetourAuth(e.Uri))
                _surDomaineAuth = true;
            if (EstHoteAuthentification(e.Uri))
            {
                Journal.Session("Navigation authentification : " + e.Uri);
                Journal.Ecrire("Navigation d'authentification dans la fenêtre principale : " + e.Uri);
            }
            return;
        }

        e.Cancel = true;
        var motif = "Navigation bloquée : hors du flux configuré. Retour au flux. " + e.Uri;
        Journal.Session(motif);
        Journal.Ecrire(motif);
        try
        {
            coeur.Navigate(_configuration.StreamUrl);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Retour au flux");
        }
    }

    private async Task DecrireNavigationAsync(CoreWebView2 coeur, CoreWebView2NavigationCompletedEventArgs e)
    {
        var url = coeur.Source;
        // NavigationCompleted porte le statut du document principal. L'interception manque
        // quand un service worker répond à la place du réseau.
        var statut = e.HttpStatusCode;
        if (statut == 0)
        {
            statut = _observateur.StatutDocument(url);
            if (statut == 0)
            {
                await Task.Delay(300);
                statut = _observateur.StatutDocument(url);
            }
        }

        var http = statut.ToString(CultureInfo.InvariantCulture);
        _dernierHttpPrincipal = statut;
        _fluxDiagnostic.NoterHttp(statut);
        var resume =
            $"NAV principale HTTP {http} succès={e.IsSuccess} WebError={e.WebErrorStatus} {url}";
        Journal.Session(resume);
        Journal.Ecrire(
            $"Document HTTP {http} {url} (WebError={e.WebErrorStatus}, succès={e.IsSuccess}, intercepté={_observateur.DocumentIntercepte(url)})");
        if (EstPageDeJeu(url))
        {
            Journal.Session("URL finale : " + url);
            Journal.Ecrire("URL finale : " + url);
        }

        try
        {
            await JournalAuth.NavigationAsync("principale", coeur, statut);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Journal d'authentification de la fenêtre principale");
        }

        var echec = !e.IsSuccess || statut >= 400;
        if (!echec)
        {
            if (IsDisposed)
                return;
            _zoneEchec.Visible = false;
            _zoneEchec.Clear();
            return;
        }

        var texte = await LireTexteVisibleAsync(coeur);
        var message = new StringBuilder();
        message.Append("Échec du chargement").AppendLine();
        message.Append("URL : ").AppendLine(url);
        message.Append("HTTP : ").AppendLine(http);
        message.Append("Erreur WebView : ").AppendLine(e.WebErrorStatus.ToString());
        message.AppendLine();
        message.AppendLine(texte.Length == 0 ? "(page sans texte visible)" : texte);

        // Log only — do not auto-open the F12 panel.
        if (!IsDisposed)
        {
            _zoneEchec.Text = message.ToString();
            _zoneEchec.Visible = false;
        }

        Journal.Session("ÉCHEC principale HTTP " + http + " WebError=" + e.WebErrorStatus + " " + url);
        Journal.Ecrire(
            "ÉCHEC document" + Environment.NewLine +
            "URL: " + url + Environment.NewLine +
            "HTTP: " + http + Environment.NewLine +
            "WebError: " + e.WebErrorStatus + Environment.NewLine +
            FormaterChaine(_observateur.CopierChaine()) + Environment.NewLine +
            "Texte visible:" + Environment.NewLine +
            texte);
    }

    private static async Task<string> LireTexteVisibleAsync(CoreWebView2 coeur)
    {
        const string script = """
            (function () {
              var texte = document.body ? document.body.innerText : "";
              if (texte.length > 2000) texte = texte.slice(0, 2000);
              return texte;
            })()
            """;
        var json = await coeur.ExecuteScriptAsync(script);
        if (string.IsNullOrWhiteSpace(json) || json == "null")
            return "";

        var texte = JsonSerializer.Deserialize<string>(json) ?? "";
        return texte.Length <= 2000 ? texte : texte[..2000];
    }

    private bool RetourApresAuthentification(CoreWebView2 coeur, CoreWebView2NavigationStartingEventArgs e)
    {
        var versAuth = EstDomaineRetourAuth(e.Uri);
        if (versAuth)
        {
            _surDomaineAuth = true;
            return false;
        }

        if (!_surDomaineAuth)
            return false;

        _surDomaineAuth = false;
        if (!_configuration.AutoRetour)
        {
            Journal.Session("Sortie d'authentification conservée : " + e.Uri);
            Journal.Ecrire("Sortie d'un domaine d'authentification conservée (auto_retour désactivé).");
            return true;
        }

        if (EstFlux(e.Uri) || EstPageTechnique(e.Uri))
            return false;

        e.Cancel = true;
        Journal.Session("Retour d'authentification annulé, reprise du flux. Destination refusée : " + e.Uri);
        Journal.Ecrire("Retour d'authentification : la navigation quitte les domaines de connexion. Reprise du flux. " + e.Uri);
        try
        {
            coeur.Navigate(_configuration.StreamUrl);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Reprise du flux après authentification");
        }

        return true;
    }

    private void ReprendreApresAuthentification()
    {
        try
        {
            if (IsDisposed || _enregistrementCookiesDemande)
                return;
            _surDomaineAuth = false;
            Activate();
            _navigateur.Focus();
            _coeur?.Navigate(_configuration.StreamUrl);
            Journal.Session("Popup fermée, retour au flux.");
            Journal.Ecrire("Popup fermée. La fenêtre principale revient à " + _configuration.StreamUrl);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Reprise après authentification");
        }
    }

    private Task OuvrirPopupAsync(string uri, Form proprietaire)
    {
        if (_environnement is null)
            throw new InvalidOperationException("Environnement WebView2 absent.");

        _popupsOuvertes++;
        Journal.Session("Popup ouverte : " + uri);
        FenetreAuth popup = null!;
        popup = new FenetreAuth(
            _environnement,
            uri,
            _configuration.StreamUrl,
            _configuration.Spoof,
            proprietaire,
            (urlFinale, http) =>
            {
                _popupsOuvertes = Math.Max(0, _popupsOuvertes - 1);
                Journal.Session("Popup fermée HTTP " + http.ToString(CultureInfo.InvariantCulture) + " " + urlFinale);
                AfficherDiagnostic(
                    "Popup fermée" + Environment.NewLine +
                    "URL finale : " + urlFinale + Environment.NewLine +
                    "HTTP : " + http.ToString(CultureInfo.InvariantCulture));
                if (proprietaire is FenetreAuth parent && !parent.IsDisposed)
                {
                    parent.Activate();
                    return;
                }

                if (_popupsOuvertes == 0 && _configuration.AutoRetour)
                    ReprendreApresAuthentification();
            },
            (suivante, parent) => OuvrirPopupAsync(suivante, parent));
        _popupSuivie = popup;
        popup.Show();
        return popup.InitialiserAsync();
    }

    private FenetreAuth? _popupSuivie;

    private void AfficherDiagnostic(string texte)
    {
        if (IsDisposed)
            return;
        if (InvokeRequired)
        {
            BeginInvoke(() => AfficherDiagnostic(texte));
            return;
        }

        var propre = SecuriteJournal.Nettoyer(texte);
        if (propre.Length == 0 || _zoneDiag.Text.Contains(propre, StringComparison.Ordinal))
            return;
        Journal.Session("Signal: " + propre.Replace(Environment.NewLine, " | "));
        Journal.Ecrire("Auth signal: " + propre.Replace(Environment.NewLine, " | "));
        // Buffer for the F12 panel only — never pop overlays on the main view.
        if (_zoneDiag.TextLength > 0)
            _zoneDiag.AppendText(Environment.NewLine + Environment.NewLine);
        _zoneDiag.AppendText(propre);
        _zoneDiag.Visible = false;
    }

    private async Task CapturerPageAsync()
    {
        CoreWebView2? coeur;
        string origine;
        int http;
        if (_popupSuivie is { IsDisposed: false, Visible: true } popup
            && popup.Coeur is not null)
        {
            coeur = popup.Coeur;
            origine = "popup";
            http = popup.DernierHttp;
        }
        else if (_coeur is not null)
        {
            coeur = _coeur;
            origine = "principale";
            http = _dernierHttpPrincipal;
        }
        else
        {
            Journal.Ecrire("Capture ignorée : aucune page.");
            return;
        }

        var texte = await PageWeb.TexteAsync(coeur.ExecuteScriptAsync, 4000);
        JournalAuth.Capture(origine, coeur.Source, http, texte);
        var httpTexte = http.ToString(CultureInfo.InvariantCulture);
        var blocFlux = new StringBuilder();
        blocFlux.Append("CAPTURE ").AppendLine(origine);
        blocFlux.Append("URL: ").AppendLine(coeur.Source);
        blocFlux.Append("HTTP: ").AppendLine(httpTexte);
        blocFlux.AppendLine("Texte visible:");
        blocFlux.Append(texte);
        Journal.Flux(blocFlux.ToString().TrimEnd());
        Journal.Session("Capture " + origine + " HTTP " + httpTexte + " " + coeur.Source);
        Journal.Ecrire("Capture de la page courante écrite dans " + Journal.CheminAuth + " et " + Journal.CheminFlux);
    }

    private async Task MarquerErreurAsync()
    {
        Journal.Session("======== MARQUE ERREUR ========");
        Journal.Session("URL au moment de la marque : " + (_coeur?.Source ?? "(aucune)"));
        AfficherDiagnostic("Erreur marquée à " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ". La session est enregistrée.");
        try
        {
            await CapturerPageAsync();
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Marque d'erreur");
        }
    }

    private bool EstPageDeJeu(string uriTexte)
    {
        return EstFicheJeu(uriTexte) || EstFicheConfiguree(uriTexte);
    }

    private bool EstFicheConfiguree(string uriTexte)
    {
        if (string.IsNullOrWhiteSpace(_configuration.FicheUrl))
            return false;
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return false;
        if (!Uri.TryCreate(_configuration.FicheUrl, UriKind.Absolute, out var fiche))
            return false;
        return uri.Host.Equals(fiche.Host, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals(fiche.AbsolutePath, StringComparison.OrdinalIgnoreCase);
    }

    private bool EstBibliotheque(string uriTexte)
    {
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return false;
        if (!Uri.TryCreate(_configuration.BibliothequeUrl, UriKind.Absolute, out var bibliotheque))
            return false;
        return uri.Host.Equals(bibliotheque.Host, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals(bibliotheque.AbsolutePath, StringComparison.OrdinalIgnoreCase);
    }

    private bool EstLancement(string uriTexte)
    {
        if (string.IsNullOrWhiteSpace(_configuration.LancementUrl))
            return false;
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return false;
        if (!Uri.TryCreate(_configuration.LancementUrl, UriKind.Absolute, out var lancement))
            return false;
        return uri.Host.Equals(lancement.Host, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals(lancement.AbsolutePath, StringComparison.OrdinalIgnoreCase);
    }

    private void JournaliserSiXbox(string uriTexte)
    {
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return;
        if (!HoteOuSousDomaine(uri.IdnHost, "xbox.com"))
            return;
        Journal.Session("Navigation xbox.com : " + uriTexte);
        Journal.Ecrire("Navigation xbox.com : " + uriTexte);
    }

    private bool EstFlux(string uriTexte)
    {
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return false;
        if (!Uri.TryCreate(_configuration.StreamUrl, UriKind.Absolute, out var flux))
            return false;
        return uri.Host.Equals(flux.Host, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith(flux.AbsolutePath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool EstPageTechnique(string uriTexte)
    {
        return uriTexte.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
            || uriTexte.StartsWith("edge:", StringComparison.OrdinalIgnoreCase)
            || uriTexte.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool EstDomaineRetourAuth(string uriTexte)
    {
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return false;
        return HoteOuSousDomaine(uri.IdnHost, "login.live.com")
            || HoteOuSousDomaine(uri.IdnHost, "login.microsoftonline.com")
            || HoteOuSousDomaine(uri.IdnHost, "account.live.com")
            || HoteOuSousDomaine(uri.IdnHost, "login.microsoft.com");
    }

    private static bool HoteOuSousDomaine(string hote, string domaine)
    {
        return hote.Equals(domaine, StringComparison.OrdinalIgnoreCase)
            || hote.EndsWith("." + domaine, StringComparison.OrdinalIgnoreCase);
    }

    private static bool EstHoteAuthentification(string uriTexte)
    {
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return false;
        var hote = uri.IdnHost;
        return hote.Equals("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
            || hote.Equals("login.live.com", StringComparison.OrdinalIgnoreCase)
            || hote.Equals("login.microsoft.com", StringComparison.OrdinalIgnoreCase)
            || hote.Equals("account.live.com", StringComparison.OrdinalIgnoreCase)
            || hote.Equals("account.microsoft.com", StringComparison.OrdinalIgnoreCase)
            || hote.Equals("login.windows.net", StringComparison.OrdinalIgnoreCase)
            || hote.EndsWith(".xboxlive.com", StringComparison.OrdinalIgnoreCase)
            || hote.Equals("sisu.xboxlive.com", StringComparison.OrdinalIgnoreCase);
    }

    private static bool EstFicheJeu(string uriTexte)
    {
        if (!Uri.TryCreate(uriTexte, UriKind.Absolute, out var uri))
            return false;
        var hote = uri.IdnHost;
        var chemin = uri.AbsolutePath;
        if (hote.Equals("play.xbox.com", StringComparison.OrdinalIgnoreCase)
            && !chemin.StartsWith("/stream", StringComparison.OrdinalIgnoreCase))
            return true;
        if (hote.EndsWith("xbox.com", StringComparison.OrdinalIgnoreCase)
            && (chemin.Contains("/games", StringComparison.OrdinalIgnoreCase)
                || chemin.Contains("/game/", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (hote.EndsWith("microsoft.com", StringComparison.OrdinalIgnoreCase)
            && chemin.Contains("/store", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static string FormaterChaine(IReadOnlyList<EtapeRedirection> chaine)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Chaîne de redirection:");
        if (chaine.Count == 0)
        {
            sb.Append("(aucune redirection observée)");
            return sb.ToString();
        }

        for (var i = 0; i < chaine.Count; i++)
        {
            var etape = chaine[i];
            sb.Append(i + 1).Append(". [")
                .Append(etape.Instant.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Append("] ")
                .Append(etape.Statut).Append(' ')
                .AppendLine(etape.Methode.Length == 0 ? "(méthode non fournie)" : etape.Methode);
            sb.Append("   URL: ").AppendLine(etape.Url);
            sb.Append("   Location: ").AppendLine(etape.Location.Length == 0 ? "(absente)" : etape.Location);
        }

        return sb.ToString().TrimEnd();
    }

    private void Recharger()
    {
        AllerAuFlux("F5");
    }

    /// <summary>F2 et le démarrage : fiche du jeu si elle est enregistrée, sinon le flux.</summary>
    private void AllerALaPageDeJeu(string origine)
    {
        try
        {
            if (_navigateur.CoreWebView2 is null)
            {
                Journal.Ecrire(origine + " ignoré : WebView2 n'est pas prêt.");
                return;
            }

            var url = PageDeDepart();
            Journal.Ecrire(origine + " : navigation vers " + url);
            Journal.Session(origine + " : " + url);
            _navigateur.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Navigation vers la page du jeu (" + origine + ")");
        }
    }

    private string PageDeDepart()
    {
        return string.IsNullOrWhiteSpace(_configuration.FicheUrl)
            ? _configuration.StreamUrl
            : _configuration.FicheUrl;
    }

    private void DefinirPageDuJeu()
    {
        if (_coeur is null || string.IsNullOrWhiteSpace(_coeur.Source))
        {
            Journal.Ecrire("fiche_url non enregistrée : aucune page.");
            Journal.Session("fiche_url non enregistrée : aucune page.");
            return;
        }

        var url = _coeur.Source;
        _configuration.EnregistrerFicheUrl(url);
        Journal.Session("fiche_url définie : " + url);
        Journal.Ecrire("fiche_url définie dans " + _configuration.Chemin + " : " + url);
    }

    private void DefinirPageBibliotheque()
    {
        if (_coeur is null || string.IsNullOrWhiteSpace(_coeur.Source))
        {
            Journal.Ecrire("bibliotheque_url non enregistrée : aucune page.");
            Journal.Session("bibliotheque_url non enregistrée : aucune page.");
            return;
        }

        var url = _coeur.Source;
        _configuration.EnregistrerBibliothequeUrl(url);
        Journal.Session("bibliotheque_url définie : " + url);
        Journal.Ecrire("bibliotheque_url définie dans " + _configuration.Chemin + " : " + url);
    }

    private void AllerALaBibliotheque()
    {
        try
        {
            if (_navigateur.CoreWebView2 is null)
            {
                Journal.Ecrire("F6 ignoré : WebView2 n'est pas prêt.");
                return;
            }

            var url = _configuration.BibliothequeUrl;
            Journal.Ecrire("F6 : navigation vers la bibliothèque. " + url);
            Journal.Session("F6 : " + url);
            _navigateur.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Navigation vers la bibliothèque");
        }
    }

    private void AllerAuLancement()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_configuration.LancementUrl))
            {
                Journal.Ecrire("F7 ignoré : lancement_url est vide.");
                Journal.Session("F7 ignoré : lancement_url est vide.");
                return;
            }

            if (_navigateur.CoreWebView2 is null)
            {
                Journal.Ecrire("F7 ignoré : WebView2 n'est pas prêt.");
                return;
            }

            var url = _configuration.LancementUrl;
            Journal.Ecrire("F7 : navigation vers le lancement. " + url);
            Journal.Session("F7 : " + url);
            _observateur.OuvrirSessionLancement();
            _navigateur.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Navigation vers le lancement");
        }
    }

    private void CopierUrlCourante()
    {
        if (!EssayerUrlActive(out var url))
        {
            Journal.Ecrire("Copie ignorée : aucune page.");
            Journal.Session("Copie ignorée : aucune page.");
            return;
        }

        Clipboard.SetText(url);
        Journal.Session("URL copiée : " + url);
        Journal.Ecrire("URL copiée dans le presse-papiers : " + url);
    }

    private bool EssayerUrlActive(out string url)
    {
        if (_popupSuivie is { IsDisposed: false, Visible: true } popup
            && popup.Coeur is not null
            && !string.IsNullOrWhiteSpace(popup.Coeur.Source))
        {
            url = popup.Coeur.Source;
            return true;
        }

        if (_coeur is not null && !string.IsNullOrWhiteSpace(_coeur.Source))
        {
            url = _coeur.Source;
            return true;
        }

        url = "";
        return false;
    }

    /// <summary>Recharge le flux sans effacer les cookies de la session en cours.</summary>
    private void AllerAuFlux(string origine)
    {
        try
        {
            if (_navigateur.CoreWebView2 is null)
            {
                Journal.Ecrire(origine + " ignoré : WebView2 n'est pas prêt.");
                return;
            }

            Journal.Ecrire(origine + " : navigation vers le flux dans la session courante. " + _configuration.StreamUrl);
            _navigateur.CoreWebView2.Navigate(_configuration.StreamUrl);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Navigation vers le flux (" + origine + ")");
        }
    }

    private async Task PurgerCookiesAsync()
    {
        if (_coeur is null)
        {
            Journal.Ecrire("Purge ignorée : WebView2 n'est pas prêt.");
            return;
        }

        var reponse = MessageBox.Show(
            this,
            "Delete all cookies for this WebView2 profile? The Xbox sign-in session will be lost.",
            "Clear cookies",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (reponse != DialogResult.Yes)
        {
            Journal.Ecrire("Purge des cookies annulée.");
            return;
        }

        PersistanceCookies.Purger(_coeur.CookieManager);
        _sessionDetectee = null;
        await RafraichirSessionAsync();
    }

    private void AppliquerVerdictFlux(string verdict)
    {
        if (IsDisposed)
            return;
        if (InvokeRequired)
        {
            BeginInvoke(() => AppliquerVerdictFlux(verdict));
            return;
        }

        var etat = _fluxDiagnostic.Etat;
        _verdictFlux.Text = verdict;
        _lectureADistance.Visible = etat == EtatFlux.AppareilRefuse;
        if (etat == EtatFlux.Lecture)
        {
            _verdictFlux.BackColor = Color.FromArgb(18, 72, 36);
            _verdictFlux.ForeColor = Color.FromArgb(120, 220, 140);
        }
        else if (etat != EtatFlux.Attente)
        {
            _verdictFlux.BackColor = Color.FromArgb(72, 18, 18);
            _verdictFlux.ForeColor = Color.FromArgb(255, 120, 120);
        }
        else
        {
            _verdictFlux.BackColor = Color.FromArgb(72, 56, 12);
            _verdictFlux.ForeColor = Color.FromArgb(255, 196, 64);
        }

        Journal.Flux(verdict);
        Journal.Session("Stream verdict: " + verdict);
        if (etat == EtatFlux.Abonnement && _coeur is not null)
            _ = _collecte.NoterBlocageAsync(_coeur);
    }

    private void AppliquerIndicateur(bool presente)
    {
        _indicateurSession.Text = presente
            ? "Xbox web session: cookies present (play.xbox.com / xboxlive.com) — likely signed in"
            : "Xbox web session: none — no play.xbox.com / xboxlive.com cookies (sign in)";
        _indicateurSession.BackColor = presente
            ? Color.FromArgb(18, 72, 36)
            : Color.FromArgb(72, 32, 24);
        _indicateurSession.ForeColor = presente
            ? Color.FromArgb(210, 255, 214)
            : Color.FromArgb(255, 214, 196);
    }

    private async Task RafraichirSessionAsync()
    {
        if (_sessionEnCours || IsDisposed || _coeur is null)
            return;

        _sessionEnCours = true;
        try
        {
            var presente = await PersistanceCookies.SessionPresenteAsync(_coeur.CookieManager);
            if (IsDisposed)
                return;

            AppliquerIndicateur(presente);
            if (_sessionDetectee == presente)
                return;

            _sessionDetectee = presente;
            Journal.Ecrire(presente
                ? "Xbox web session: cookies present (play.xbox.com / xboxlive.com)."
                : "Xbox web session: none (no play.xbox.com / xboxlive.com cookies).");
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Lecture de la session");
        }
        finally
        {
            _sessionEnCours = false;
        }
    }

    private void BasculerPanneau()
    {
        _panneau.Visible = !_panneau.Visible;
        // Diagnostics stay inside F12; never leave floating banners on the game view.
        _zoneDiag.Visible = false;
        if (!_panneau.Visible)
            return;

        if (_zoneEchec.TextLength > 0)
            _zoneEchec.Visible = true;
        _zone.SelectionStart = _zone.TextLength;
        _zone.ScrollToCaret();
    }

    /// <summary>F11 : masque bandeaux + panneau + diag pour une capture d'écran propre.</summary>
    private void BasculerModeCapture()
    {
        _modeCapture = !_modeCapture;
        _barreFlux.Visible = !_modeCapture;
        _indicateurSession.Visible = !_modeCapture;
        if (_modeCapture)
        {
            _panneau.Visible = false;
            _zoneDiag.Visible = false;
            _zoneEchec.Visible = false;
        }
        Journal.Ecrire(_modeCapture
            ? "Screenshot mode: overlays hidden (F11 to show again)."
            : "Screenshot mode: overlays shown again.");
    }

    private async void SonderAsync(object? sender, EventArgs e)
    {
        if (_sondeEnCours || IsDisposed || _navigateur.CoreWebView2 is null)
            return;

        _sondeEnCours = true;
        try
        {
            await RafraichirSessionAsync();
            var json = await _navigateur.CoreWebView2.ExecuteScriptAsync(ScriptSonde);
            var releve = InterpreterSonde(json);
            _dernierReleve = releve;
            _derniereErreurSonde = null;
            if (!IsDisposed)
                _zoneSonde.Text = FormaterSonde(releve);
            try
            {
                File.WriteAllText(
                    Path.Combine(Journal.Dossier, "manette.txt"),
                    DateTime.Now.ToString("HH:mm:ss") + "  manettes : " + (releve.Manettes ?? "(indisponible)"));
            }
            catch { }
            if (!_sondeJournalisee)
            {
                _sondeJournalisee = true;
                Journal.Ecrire("Sonde JS" + Environment.NewLine + FormaterSonde(releve));
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed)
                return;

            _zoneSonde.Text = "JS probe unavailable: " + ex.Message
                + (_dernierReleve is null ? "" : Environment.NewLine + Environment.NewLine + FormaterSonde(_dernierReleve));
            if (!string.Equals(_derniereErreurSonde, ex.Message, StringComparison.Ordinal))
            {
                _derniereErreurSonde = ex.Message;
                Journal.Erreur(ex, "JavaScript probe");
            }
        }
        finally
        {
            _sondeEnCours = false;
        }
    }

    private ReleveJs InterpreterSonde(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null")
            throw new InvalidOperationException("La page n'a pas renvoyé d'environnement JavaScript.");

        using var document = JsonDocument.Parse(json);
        var racine = document.RootElement;
        return new ReleveJs
        {
            Instant = DateTime.Now,
            UserAgent = LireTexte(racine, "userAgent"),
            Platform = LireTexte(racine, "platform"),
            MaxTouchPoints = LireEntier(racine, "maxTouchPoints"),
            ScreenWidth = LireEntier(racine, "screenWidth"),
            ScreenHeight = LireEntier(racine, "screenHeight"),
            DevicePixelRatio = LireDouble(racine, "devicePixelRatio"),
            Brands = FormaterMarquesObservees(racine),
            Mobile = LireBooleen(racine, "mobile"),
            UaPlatform = LireTexte(racine, "uaPlatform"),
            Manettes = FormaterManettes(racine)
        };
    }

    private static string FormaterManettes(JsonElement racine)
    {
        var prefixe = "";
        if (racine.TryGetProperty("hasFocus", out var focus) && focus.ValueKind == JsonValueKind.False)
            prefixe += "[WebView SANS focus — clique dans la fenêtre] ";
        if (racine.TryGetProperty("manetteEvt", out var evt) && evt.ValueKind == JsonValueKind.Object)
        {
            var vu = evt.TryGetProperty("vu", out var v) && v.ValueKind == JsonValueKind.True;
            if (vu)
            {
                var idEvt = evt.TryGetProperty("id", out var ie) ? ie.GetString() ?? "" : "";
                prefixe += "[connexion captée : " + idEvt + "] ";
            }
        }

        if (!racine.TryGetProperty("gamepads", out var manettes) || manettes.ValueKind == JsonValueKind.Null)
            return prefixe + "API indisponible";
        if (manettes.ValueKind != JsonValueKind.Array || manettes.GetArrayLength() == 0)
            return prefixe + "aucune (appuie sur un bouton, fenêtre au premier plan)";

        var lignes = new List<string>();
        foreach (var manette in manettes.EnumerateArray())
        {
            var index = manette.TryGetProperty("index", out var ix) && ix.TryGetInt32(out var ni) ? ni : -1;
            var id = manette.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
            var mapping = manette.TryGetProperty("mapping", out var m) ? m.GetString() ?? "" : "";
            var boutons = manette.TryGetProperty("buttons", out var b) && b.TryGetInt32(out var nb) ? nb : 0;
            var presse = manette.TryGetProperty("boutonPresse", out var p) && p.TryGetInt32(out var np) ? np : -1;
            var dernier = manette.TryGetProperty("dernierBouton", out var d) && d.TryGetInt32(out var nd) ? nd : presse;
            lignes.Add("  #" + index.ToString(CultureInfo.InvariantCulture)
                + " " + id
                + " [mapping=" + (mapping.Length == 0 ? "(vide)" : mapping)
                + ", boutons=" + boutons
                + ", dernier bouton=" + (dernier >= 0 ? dernier.ToString(CultureInfo.InvariantCulture) : "aucun")
                + ", pressé=" + (presse >= 0 ? presse.ToString(CultureInfo.InvariantCulture) : "aucun") + "]");
        }

        return (prefixe.Length == 0 ? "" : prefixe) + Environment.NewLine + string.Join(Environment.NewLine, lignes);
    }

    private string FormaterSonde(ReleveJs releve)
    {
        var sb = new StringBuilder();
        sb.Append("Probe ").AppendLine(releve.Instant.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        sb.AppendLine(_sessionDetectee == true
            ? "Xbox web session: cookies present"
            : "Xbox web session: none");
        if (!_configuration.Spoof)
        {
            sb.AppendLine("spoof off — stock WebView2 UA, no forced headers, no JS inject");
            sb.AppendLine("navigator.userAgent");
            sb.AppendLine("  observed: " + (releve.UserAgent ?? "(unavailable)"));
            sb.AppendLine("navigator.platform");
            sb.AppendLine("  observed: " + (releve.Platform ?? "(unavailable)"));
            sb.AppendLine("gamepads: " + (releve.Manettes ?? "(unavailable)"));
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine(LigneComparaison(
            "navigator.userAgent",
            releve.UserAgent,
            _configuration.UserAgentEffectif));
        sb.AppendLine(LigneComparaison(
            "navigator.platform",
            releve.Platform,
            _configuration.JsEnv.Platform));
        sb.AppendLine(LigneComparaison(
            "navigator.maxTouchPoints",
            FormaterEntier(releve.MaxTouchPoints),
            _configuration.JsEnv.MaxTouchPoints.ToString(CultureInfo.InvariantCulture)));
        sb.AppendLine(LigneComparaison(
            "screen.width",
            FormaterEntier(releve.ScreenWidth),
            _configuration.JsEnv.ScreenWidth.ToString(CultureInfo.InvariantCulture)));
        sb.AppendLine(LigneComparaison(
            "screen.height",
            FormaterEntier(releve.ScreenHeight),
            _configuration.JsEnv.ScreenHeight.ToString(CultureInfo.InvariantCulture)));
        sb.AppendLine(LigneComparaison(
            "devicePixelRatio",
            FormaterDouble(releve.DevicePixelRatio),
            FormaterDouble(_configuration.JsEnv.DevicePixelRatio)));
        sb.AppendLine(LigneComparaison(
            "navigator.userAgentData.brands",
            releve.Brands,
            Spoof.FormaterMarques(_configuration.JsEnv.UaBrands, versionComplete: null)));
        sb.AppendLine(LigneComparaison(
            "navigator.userAgentData.mobile",
            releve.Mobile,
            "false"));
        sb.AppendLine(LigneComparaison(
            "navigator.userAgentData.platform",
            releve.UaPlatform,
            _configuration.JsEnv.Platform));
        sb.AppendLine("gamepads: " + (releve.Manettes ?? "(unavailable)"));
        return sb.ToString().TrimEnd();
    }

    private static string LigneComparaison(string nom, string? observe, string? attendu)
    {
        var marqueur = attendu is null
            ? "—"
            : string.Equals(observe, attendu, StringComparison.Ordinal) ? "OK" : "DIFF";
        return nom + "  " + marqueur + Environment.NewLine
            + "  observed: " + (observe ?? "(unavailable)") + Environment.NewLine
            + "  expected: " + (attendu ?? "—");
    }

    private void ExporterRapport()
    {
        try
        {
            var dossier = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PlayAsTV");
            Directory.CreateDirectory(dossier);
            var chemin = Path.Combine(dossier, "rapport-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".txt");
            File.WriteAllText(chemin, ConstruireRapport(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Journal.Ecrire("Rapport exporté : " + chemin);
            MessageBox.Show(chemin, "Report exported", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Export report");
            MessageBox.Show(ex.Message, "Export report", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private string ConstruireRapport()
    {
        var sb = new StringBuilder();
        sb.Append("Profile: ").AppendLine(_configuration.Chemin);
        sb.AppendLine(_verdictFlux.Text);
        sb.Append("URL: ").AppendLine(_configuration.StreamUrl);
        sb.Append("spoof: ").AppendLine(_configuration.Spoof ? "yes" : "no");
        sb.Append("Xbox web session: ").AppendLine(_sessionDetectee == true
            ? "cookies present (play.xbox.com / xboxlive.com)"
            : "none");
        sb.Append("collect_mode : ").AppendLine(_configuration.CollectMode);
        sb.AppendLine();
        sb.AppendLine("UA attendu");
        sb.AppendLine(_configuration.UserAgentEffectif);
        sb.AppendLine();
        sb.AppendLine("En-têtes attendus");
        if (_configuration.Headers.Count == 0)
            sb.AppendLine("(aucun)");
        else
        {
            foreach (var entete in _configuration.Headers)
                sb.Append(entete.Key).Append(": ").AppendLine(entete.Value);
        }

        sb.AppendLine();
        sb.AppendLine("Valeurs JS observées");
        sb.AppendLine(_dernierReleve is null
            ? "(aucune sonde)"
            : FormaterSonde(_dernierReleve));
        sb.AppendLine();
        sb.AppendLine("Chaîne de redirection");

        var chaine = _observateur.CopierChaine();
        if (chaine.Count == 0)
        {
            sb.AppendLine("(aucune redirection observée)");
            return sb.ToString();
        }

        for (var i = 0; i < chaine.Count; i++)
        {
            var etape = chaine[i];
            sb.Append(i + 1).Append(". [")
                .Append(etape.Instant.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Append("] ")
                .Append(etape.Statut).Append(' ')
                .AppendLine(etape.Methode.Length == 0 ? "(méthode non fournie)" : etape.Methode);
            sb.Append("   URL: ").AppendLine(etape.Url);
            sb.Append("   Location: ").AppendLine(etape.Location.Length == 0 ? "(absente)" : etape.Location);
        }

        return sb.ToString();
    }

    private void RafraichirJournal(object? sender, EventArgs e)
    {
        try
        {
            var lignes = Journal.RecupererAffichage();
            if (lignes.Count == 0)
                return;

            _zone.AppendText(string.Join(Environment.NewLine, lignes));
            _zone.AppendText(Environment.NewLine);

            const int maxCaracteres = 180_000;
            if (_zone.TextLength > maxCaracteres)
            {
                var texte = _zone.Text;
                var debut = texte.IndexOf('\n', Math.Max(0, texte.Length - maxCaracteres));
                _zone.Text = debut >= 0 ? texte[(debut + 1)..] : texte[^maxCaracteres..];
            }

            if (_panneau.Visible)
            {
                _zone.SelectionStart = _zone.TextLength;
                _zone.ScrollToCaret();
            }
        }
        catch (Exception ex)
        {
            _rafraichissement.Stop();
            System.Diagnostics.Debug.WriteLine(ex);
            Journal.Erreur(ex, "Affichage du journal");
        }
    }

    private static string? LireTexte(JsonElement objet, string champ)
    {
        if (!objet.TryGetProperty(champ, out var valeur) || valeur.ValueKind == JsonValueKind.Null)
            return null;
        return valeur.ValueKind == JsonValueKind.String ? valeur.GetString() : valeur.ToString();
    }

    private static int? LireEntier(JsonElement objet, string champ)
    {
        if (!objet.TryGetProperty(champ, out var valeur) || valeur.ValueKind != JsonValueKind.Number)
            return null;
        return valeur.TryGetInt32(out var nombre) ? nombre : null;
    }

    private static double? LireDouble(JsonElement objet, string champ)
    {
        if (!objet.TryGetProperty(champ, out var valeur) || valeur.ValueKind != JsonValueKind.Number)
            return null;
        return valeur.TryGetDouble(out var nombre) ? nombre : null;
    }

    private static string? FormaterMarquesObservees(JsonElement racine)
    {
        if (!racine.TryGetProperty("brands", out var marques) || marques.ValueKind == JsonValueKind.Null)
            return null;
        if (marques.ValueKind != JsonValueKind.Array)
            return marques.ToString();

        var liste = new List<Dictionary<string, string>>();
        foreach (var element in marques.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                continue;

            var marque = element.TryGetProperty("brand", out var nom) && nom.ValueKind == JsonValueKind.String
                ? nom.GetString() ?? ""
                : "";
            var version = "";
            if (element.TryGetProperty("version", out var valeurVersion))
            {
                version = valeurVersion.ValueKind == JsonValueKind.String
                    ? valeurVersion.GetString() ?? ""
                    : valeurVersion.ToString();
            }

            liste.Add(new Dictionary<string, string>
            {
                ["brand"] = marque,
                ["version"] = version
            });
        }

        return JsonSerializer.Serialize(liste);
    }

    private static string? LireBooleen(JsonElement objet, string champ)
    {
        if (!objet.TryGetProperty(champ, out var valeur))
            return null;
        return valeur.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static string? FormaterEntier(int? valeur)
    {
        return valeur?.ToString(CultureInfo.InvariantCulture);
    }

    private static string? FormaterDouble(double? valeur)
    {
        return valeur?.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private sealed class ReleveJs
    {
        public required DateTime Instant { get; init; }
        public string? UserAgent { get; init; }
        public string? Platform { get; init; }
        public int? MaxTouchPoints { get; init; }
        public int? ScreenWidth { get; init; }
        public int? ScreenHeight { get; init; }
        public double? DevicePixelRatio { get; init; }
        public string? Brands { get; init; }
        public string? Mobile { get; init; }
        public string? UaPlatform { get; init; }
        public string? Manettes { get; init; }
    }
}

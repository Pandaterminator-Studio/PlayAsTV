using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace PlayAsTV;

/// <summary>
/// Relevé par lancement, à côté de journal-flux.log.
/// Le handle reste ouvert et chaque ligne est écrite puis vidée tout de suite :
/// le journal général, lui, reste différé pour ne pas bloquer le flux.
/// </summary>
internal sealed partial class CollecteDiagnostic
{
    private const int CorpsRequete = 3000;
    private const int CorpsReponse = 1500;
    private const int CorpsReponseLong = 4000;
    private const int CorpsReseau = 500;

    private static readonly JsonWriterOptions EcritureLigne = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions JsonIndente = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    [GeneratedRegex("console-only|Streamable|streamable|console|PC", RegexOptions.CultureInvariant)]
    private static partial Regex MarquesClassification();

    private readonly ConfigurationClient _configuration;
    private readonly object _verrou = new();
    private readonly List<string> _navigations = new();
    private readonly List<GssvEntree> _gssv = new();
    private readonly List<string> _extraits = new();
    private readonly List<string> _erreurs = new();
    private readonly List<JsonObject> _evenements = new();
    private FileStream? _flux;
    private StreamWriter? _ecrivain;
    private string _cheminJsonl = "";
    private string _cheminJson = "";
    private string _cheminTxt = "";
    private string _runId = "";
    private string _profil = "";
    private long _debutMs;
    private string _ua = "";
    private string _derniereUrl = "";
    private string? _adaptateur;
    private string? _storepagesPlatform;
    private string _raisonArret = "";
    private bool _debutEcrit;
    private bool _blocageDetecte;
    private bool _blocageJournalise;
    private string? _blocageExtrait;
    private readonly FluxDiagnostic _diagnostic;
    private int _fini;
    private string? _gsToken;
    private string? _xbl3;
    private string? _jwtStockage;
    private string? _msaAcces;
    private string? _msaRefresh;
    private string? _msaConsole;
    private string _baseUri = "";
    private string _nomRegion = "";
    private string _deviceInfo = "";
    private int _tokenFourniJournalise;

    public CollecteDiagnostic(ConfigurationClient configuration, FluxDiagnostic diagnostic)
    {
        _configuration = configuration;
        _diagnostic = diagnostic;
    }

    public static string Script { get; } = """
        (function () {
          if (window.__collecteXbox) return;
          window.__collecteXbox = true;

          function poster(objet) {
            try {
              if (window.chrome && window.chrome.webview)
                window.chrome.webview.postMessage(JSON.stringify(objet));
            } catch (e) {}
          }

          function tranche(texte, max) {
            texte = texte == null ? "" : String(texte);
            return texte.length <= max ? texte : texte.slice(0, max);
          }

          function lireEntetes(h) {
            var o = {};
            if (!h) return o;
            try {
              if (typeof Headers !== "undefined" && h instanceof Headers) {
                h.forEach(function (v, k) { o[k] = v; });
                return o;
              }
            } catch (e) {}
            if (Array.isArray(h)) {
              for (var i = 0; i < h.length; i++) {
                if (h[i] && h[i].length >= 2) o[String(h[i][0])] = String(h[i][1]);
              }
              return o;
            }
            if (typeof h === "object") {
              for (var cle in h) {
                if (Object.prototype.hasOwnProperty.call(h, cle)) o[cle] = String(h[cle]);
              }
            }
            return o;
          }

          function urlDe(input) {
            try {
              if (typeof input === "string") return new URL(input, location.href).href;
              if (input && input.url) return new URL(input.url, location.href).href;
            } catch (e) {}
            return String(input || "");
          }

          function hote(url) {
            try { return new URL(url, location.href).hostname; } catch (e) { return ""; }
          }

          function cheminDe(url) {
            try { return new URL(url, location.href).pathname; } catch (e) { return ""; }
          }

          function estGssv(url) {
            var h = hote(url);
            return h === "gssv-play-prod.xboxlive.com" || h.endsWith(".gssv-play-prod.xboxlive.com");
          }

          function estStore(url) {
            return hote(url) === "storepages.xboxservices.com";
          }

          function estXsts(url) {
            var h = hote(url);
            return h === "xsts.auth.xboxlive.com" || h === "sisu.xboxlive.com";
          }

          function estUserAuth(url) {
            var h = hote(url);
            var chemin = cheminDe(url);
            return (h === "user.auth.xboxlive.com" && chemin.indexOf("/user/authenticate") >= 0)
              || (h === "sisu.xboxlive.com" && chemin.indexOf("/authorize") >= 0);
          }

          function estLoginOuTitles(url) {
            var chemin = cheminDe(url);
            return chemin.indexOf("/v2/titles") >= 0 || chemin.indexOf("/v2/login/user") >= 0;
          }

          function estLoginUser(url) {
            return cheminDe(url).indexOf("/v2/login/user") >= 0;
          }

          function moduleCycle(texte) {
            if (!texte) return "";
            if (texte.indexOf("_TizenApplicationLifecycleAdaptor") >= 0) return "_TizenApplicationLifecycleAdaptor";
            if (texte.indexOf("_WindowsApplicationLifecycleAdaptor") >= 0) return "_WindowsApplicationLifecycleAdaptor";
            if (texte.indexOf("ApplicationLifecycleAdaptor") >= 0) return "autre";
            return "";
          }

          var modulesVus = {};
          function voirModule(texte) {
            var module = moduleCycle(texte);
            if (!module || modulesVus[module]) return;
            modulesVus[module] = true;
            poster({ type: "adapter", module: module });
          }

          function voirScripts() {
            try {
              var scripts = document.scripts;
              for (var i = 0; i < scripts.length; i++) voirModule(scripts[i].src || "");
            } catch (e) {}
            try {
              var entrees = performance.getEntriesByType("resource");
              for (var j = 0; j < entrees.length; j++) voirModule(entrees[j].name || "");
            } catch (e2) {}
          }

          function pont() {
            if (window.top !== window) return;
            poster({
              type: "pont-tizen",
              tizen: typeof window.tizen,
              avplay: typeof window.avplay,
              b2bapis: typeof window.b2bapis,
              webapis: typeof window.webapis
            });
          }

          function pileCourte() {
            try {
              return String((new Error()).stack || "").split("\n").slice(0, 10).join("\n");
            } catch (e) { return ""; }
          }

          function noterRepli(url, declencheur) {
            var brut = url == null || url === "" ? location.href : String(url);
            var vers = brut;
            var chemin = "";
            try {
              var u = new URL(brut, location.href);
              vers = u.href;
              chemin = u.pathname;
            } catch (e) {
              chemin = brut;
            }
            if (chemin.indexOf("/products/") < 0) return;
            poster({ type: "repli", vers: vers, declencheur: declencheur, pile: pileCourte() });
            // Refus client : redirection stream → fiche produit, souvent sans /v5/sessions.
            try { capturerMessageUiApresEchecSession(); } catch (eUi) {}
          }

          function nav() {
            if (window.top !== window) return;
            poster({ type: "nav", url: location.href, ua: navigator.userAgent });
            pont();
          }

          function collecteStockage() {
            if (window.top !== window) return;
            try {
              var lk = [], sk = [];
              for (var i = 0; i < localStorage.length; i++) lk.push(localStorage.key(i));
              for (var j = 0; j < sessionStorage.length; j++) sk.push(sessionStorage.key(j));
              poster({ type: "stockage", local: lk, session: sk });
            } catch (e) {}
            try {
              chercherJwt(localStorage, "local");
              chercherJwt(sessionStorage, "session");
            } catch (e2) {}
          }

          function contientToken(s) {
            return !!s && (s.indexOf("eyJ") >= 0 || s.indexOf("EwAIA") >= 0 || s.indexOf("M.C") >= 0);
          }

          function texteDe(v) {
            try { return typeof v === "string" ? v : JSON.stringify(v); } catch (e) { return ""; }
          }

          function chercherJwt(store, genre) {
            for (var i = 0; i < store.length; i++) {
              var cle = store.key(i);
              var val = "";
              try { val = store.getItem(cle) || ""; } catch (e) { continue; }
              if (contientToken(val)) {
                poster({ type: "stockage-jwt", source: genre, cle: cle, apercu: val.slice(0, 40), valeur: val });
              }
            }
          }

          function collecteMsa() {
            if (window.top !== window) return;
            var acces = "", scope = "", refresh = "", console = "";
            try {
              for (var i = 0; i < localStorage.length; i++) {
                var cle = localStorage.key(i);
                var val = "";
                try { val = localStorage.getItem(cle) || ""; } catch (e) { continue; }
                if (val.charAt(0) !== "{") continue;
                var o;
                try { o = JSON.parse(val); } catch (e2) { continue; }
                var ct = o.credentialType || "";
                if ((ct === "AccessToken" || ct === "AccessToken_With_AuthScheme") && o.secret) {
                  var target = o.target || "";
                  var ref = target + " " + cle;
                  if (target.indexOf("user.auth.xboxlive.com") >= 0) {
                    acces = o.secret; scope = target;
                  }
                  if (ref.indexOf("xbox_cloud_console_transfer_token") >= 0) {
                    console = o.secret;
                  }
                } else if (ct === "RefreshToken" && o.secret && !refresh) {
                  refresh = o.secret;
                }
              }
            } catch (e3) {}
            poster({ type: "msa-cache", acces: acces, scope: scope, refresh: refresh, console: console });
          }

          function collecteIdb() {
            if (window.top !== window) return;
            if (!window.indexedDB || typeof indexedDB.databases !== "function") return;
            indexedDB.databases().then(function (bases) {
              (bases || []).forEach(function (info) {
                var nom = info && info.name;
                if (!nom) return;
                var ouverture;
                try { ouverture = indexedDB.open(nom); } catch (e) { return; }
                ouverture.onsuccess = function () {
                  var db = ouverture.result;
                  var stores = [];
                  try { for (var i = 0; i < db.objectStoreNames.length; i++) stores.push(db.objectStoreNames[i]); } catch (e) {}
                  if (!stores.length) {
                    poster({ type: "idb", base: nom, stores: [], cles: [] });
                    try { db.close(); } catch (e) {}
                    return;
                  }
                  var tx;
                  try { tx = db.transaction(stores, "readonly"); }
                  catch (e) { try { db.close(); } catch (e2) {} return; }
                  var clesToutes = [];
                  var restants = stores.length;
                  function finStore() {
                    restants--;
                    if (restants <= 0) poster({ type: "idb", base: nom, stores: stores, cles: clesToutes });
                  }
                  stores.forEach(function (nomStore) {
                    var store;
                    try { store = tx.objectStore(nomStore); } catch (e) { finStore(); return; }
                    try {
                      var reqCles = store.getAllKeys();
                      reqCles.onsuccess = function () {
                        try { (reqCles.result || []).forEach(function (k) { clesToutes.push(nomStore + ":" + String(k)); }); } catch (e) {}
                        finStore();
                      };
                      reqCles.onerror = function () { finStore(); };
                    } catch (e) { finStore(); }
                    try {
                      var curReq = store.openCursor();
                      curReq.onsuccess = function () {
                        var cur = curReq.result;
                        if (!cur) return;
                        var t = texteDe(cur.value);
                        if (contientToken(t))
                          poster({ type: "idb-valeur", base: nom, store: nomStore, cle: String(cur.key), debut: t.slice(0, 40) });
                        cur.continue();
                      };
                    } catch (e) {}
                  });
                  tx.oncomplete = function () { try { db.close(); } catch (e) {} };
                };
                ouverture.onerror = function () {};
              });
            }, function () {});
          }

          if (window.top === window) {
            poster({ type: "debut", ua: navigator.userAgent });
            nav();
            collecteStockage();
            collecteIdb();
            collecteMsa();
            setTimeout(collecteStockage, 5000);
            setTimeout(collecteIdb, 5000);
            setTimeout(collecteMsa, 5000);
            setTimeout(collecteStockage, 12000);
            setTimeout(collecteIdb, 12000);
            setTimeout(collecteMsa, 12000);

            var manetteVue = {};
            window.addEventListener("gamepadconnected", function (e) {
              var g = e.gamepad || {};
              manetteVue[g.index] = true;
              poster({ type: "manette", evt: "connecte", index: g.index, id: g.id,
                mapping: g.mapping, boutons: g.buttons ? g.buttons.length : 0, axes: g.axes ? g.axes.length : 0 });
            });
            window.addEventListener("gamepaddisconnected", function (e) {
              var g = e.gamepad || {};
              poster({ type: "manette", evt: "deconnecte", index: g.index, id: g.id });
            });
            setInterval(function () {
              try {
                var gs = navigator.getGamepads ? navigator.getGamepads() : [];
                for (var i = 0; i < gs.length; i++) {
                  var g = gs[i];
                  if (!g || manetteVue[g.index]) continue;
                  manetteVue[g.index] = true;
                  poster({ type: "manette", evt: "sondee", index: g.index, id: g.id,
                    mapping: g.mapping, boutons: g.buttons ? g.buttons.length : 0, axes: g.axes ? g.axes.length : 0 });
                }
              } catch (e) {}
            }, 1000);

            // Scan UI périodique des messages de refus (appareil / compatible / impossible).
            setInterval(function () {
              try { posterMessageUiSiNouveau(texteVisibleUi()); } catch (e) {}
            }, 2000);
          }

          var pushState = history.pushState;
          history.pushState = function () {
            noterRepli(arguments.length >= 3 ? arguments[2] : location.href, "pushState");
            var resultat = pushState.apply(this, arguments);
            nav();
            return resultat;
          };
          var replaceState = history.replaceState;
          history.replaceState = function () {
            noterRepli(arguments.length >= 3 ? arguments[2] : location.href, "replaceState");
            var resultat = replaceState.apply(this, arguments);
            nav();
            return resultat;
          };
          try {
            var protoLoc = Object.getPrototypeOf(window.location);
            var descHref = Object.getOwnPropertyDescriptor(protoLoc, "href")
              || Object.getOwnPropertyDescriptor(Location.prototype, "href");
            if (descHref && descHref.get && descHref.set) {
              Object.defineProperty(window.location, "href", {
                configurable: true,
                enumerable: true,
                get: function () { return descHref.get.call(window.location); },
                set: function (v) {
                  noterRepli(v, "href");
                  descHref.set.call(window.location, v);
                }
              });
            }
          } catch (eHref) {}
          try {
            var assignOrigine = window.location.assign.bind(window.location);
            window.location.assign = function (url) {
              noterRepli(url, "assign");
              return assignOrigine(url);
            };
          } catch (eAssign) {}
          window.addEventListener("beforeunload", function () { nav(); });
          voirScripts();
          setInterval(voirScripts, 1000);

          var erreurOrigine = console.error;
          console.error = function () {
            try {
              var parts = [];
              for (var i = 0; i < arguments.length; i++) parts.push(String(arguments[i]));
              poster({ type: "erreur-item", message: parts.join(" ") });
            } catch (e) {}
            return erreurOrigine.apply(this, arguments);
          };
          window.addEventListener("unhandledrejection", function (ev) {
            var message = "unhandledrejection";
            try { if (ev && ev.reason != null) message = String(ev.reason); } catch (e) {}
            poster({ type: "erreur-item", message: message });
          });

          function corpsMax(url, methode) {
            if (estLoginUser(url)) return 0;
            var chemin = cheminDe(url);
            if (String(methode).toUpperCase() === "POST" && chemin.indexOf("/v2/titles") >= 0)
              return 4000;
            return 1500;
          }

          function tronquerSelon(texte, max) {
            if (!max) return texte == null ? "" : String(texte);
            return tranche(texte, max);
          }

          function typeBinaire(reponse) {
            try {
              var type = (reponse.headers && reponse.headers.get("content-type")) || "";
              return /^(image|video|audio|font)\//i.test(type) || /octet-stream|wasm/i.test(type);
            } catch (e) { return false; }
          }

          function texteVisibleUi() {
            var mots = /compatible|appareil|device|impossible/i;
            var candidats = document.querySelectorAll("h1,h2,h3,h4,p,span,div,li,button,section,article,[role='alert'],[role='status']");
            var vus = {};
            var trouvaille = [];
            for (var i = 0; i < candidats.length; i++) {
              var el = candidats[i];
              if (!el || el.children && el.children.length > 8) continue;
              var t = (el.innerText || el.textContent || "").replace(/\s+/g, " ").trim();
              if (t.length < 8 || t.length > 500) continue;
              if (!mots.test(t)) continue;
              if (vus[t]) continue;
              vus[t] = true;
              trouvaille.push(t);
              if (trouvaille.length >= 5) break;
            }
            return trouvaille.join(" | ");
          }

          var derniersMessagesUi = {};
          function posterMessageUiSiNouveau(texte) {
            if (!texte || derniersMessagesUi[texte]) return;
            derniersMessagesUi[texte] = true;
            poster({ type: "message-ui", texte: tranche(texte, 1000) });
          }

          function capturerMessageUiApresEchecSession() {
            var delais = [300, 1000, 2500, 5000, 8000];
            for (var i = 0; i < delais.length; i++) {
              (function (ms) {
                setTimeout(function () {
                  try { posterMessageUiSiNouveau(texteVisibleUi()); } catch (e) {}
                }, ms);
              })(delais[i]);
            }
          }

          function publierReponse(url, methode, status, texte) {
            voirModule(url);
            voirModule(tranche(texte, 500000));
            if (estGssv(url)) {
              poster({
                type: "gssv-resp",
                url: url,
                status: status,
                methode: methode,
                body: tronquerSelon(texte, corpsMax(url, methode))
              });
              try {
                if (status >= 400 && String(url).indexOf("/v5/sessions") >= 0)
                  capturerMessageUiApresEchecSession();
              } catch (eUi) {}
            }
            if (estStore(url)) {
              var client = "";
              var platform = "";
              try {
                var params = new URL(url, location.href).searchParams;
                client = params.get("client") || "";
                platform = params.get("platform") || "";
              } catch (e) {}
              poster({
                type: "storepages",
                url: url,
                client: client,
                platform: platform,
                body: tranche(texte, 500000)
              });
            }
            if (estXsts(url)) {
              poster({
                type: "xsts",
                url: url,
                status: status,
                body: tranche(texte, 1500)
              });
            }
            if (estUserAuth(url)) {
              poster({
                type: "user-auth",
                methode: methode,
                url: url,
                status: status,
                body: tranche(texte, 2000)
              });
            }
          }

          function publierReseau(url, methode, status, texte, rejet) {
            poster({
              type: "reseau",
              methode: methode,
              url: url,
              status: status,
              body: tranche(texte, 500)
            });
            if (rejet || status >= 400) {
              poster({
                type: "reseau-echec",
                methode: methode,
                url: url,
                status: status,
                message: rejet || (String(status) + " " + url)
              });
            }
            if (rejet || (status && status !== 200)) {
              poster({
                type: "arret-raison",
                raison: rejet || (String(status) + " " + methode + " " + url)
              });
            }
          }

          function lireCorpsInit(body) {
            if (body == null) return Promise.resolve("");
            if (typeof body === "string") return Promise.resolve(body);
            try {
              if (typeof URLSearchParams !== "undefined" && body instanceof URLSearchParams)
                return Promise.resolve(body.toString());
            } catch (e) {}
            try {
              if (typeof FormData !== "undefined" && body instanceof FormData) {
                var parts = [];
                body.forEach(function (v, k) { parts.push(String(k) + "=" + String(v)); });
                return Promise.resolve(parts.join("&"));
              }
            } catch (e2) {}
            try {
              if (typeof Blob !== "undefined" && body instanceof Blob)
                return body.text();
            } catch (e3) {}
            try { return Promise.resolve(String(body)); } catch (e4) { return Promise.resolve(""); }
          }

          function lireCorpsFetch(input, init) {
            try {
              if (typeof Request !== "undefined" && input instanceof Request) {
                return input.clone().text().then(function (c) {
                  if (c) return c;
                  return lireCorpsInit(init && init.body);
                }, function () { return lireCorpsInit(init && init.body); });
              }
            } catch (e) {}
            return lireCorpsInit(init && init.body);
          }

          function posterGssvReq(url, methode, entetes, corps) {
            if (!estGssv(url)) return;
            poster({
              type: "gssv-req",
              methode: methode,
              url: url,
              headers: entetes,
              body: estLoginOuTitles(url) ? String(corps || "") : tranche(corps, 3000)
            });
          }

          function appliquerTokenFourni(url, methode, corps) {
            try {
              var fourni = window.__xstsTokenFourni;
              if (!fourni || typeof fourni !== "string" || !fourni.length) return { corps: corps, remplace: false };
              if (String(methode).toUpperCase() !== "POST") return { corps: corps, remplace: false };
              if (!estLoginUser(url)) return { corps: corps, remplace: false };
              if (!corps) return { corps: corps, remplace: false };
              var objet = JSON.parse(corps);
              if (!objet || typeof objet !== "object") return { corps: corps, remplace: false };
              objet.token = fourni;
              poster({ type: "token-fourni", utilise: true });
              return { corps: JSON.stringify(objet), remplace: true };
            } catch (e) {
              return { corps: corps, remplace: false };
            }
          }

          var fetchOrigine = window.fetch;
          if (typeof fetchOrigine === "function") {
            window.fetch = function (input, init) {
              var url = urlDe(input);
              var methode = (init && init.method) || (input && input.method) || "GET";
              var entetes = lireEntetes(init && init.headers);
              if ((!init || !init.headers) && input && input.headers) entetes = lireEntetes(input.headers);
              var argsFetch = arguments;
              return lireCorpsFetch(input, init).then(function (corpsLu) {
                var applique = appliquerTokenFourni(url, methode, corpsLu);
                var corps = applique.corps;
                posterGssvReq(url, methode, entetes, corps);
                voirModule(url);
                if (applique.remplace) {
                  var init2 = Object.assign({}, init || {});
                  init2.method = methode;
                  init2.body = corps;
                  if (typeof Request !== "undefined" && input instanceof Request) {
                    return fetchOrigine.call(window, new Request(url, init2));
                  }
                  return fetchOrigine.call(window, url, init2);
                }
                return fetchOrigine.apply(window, argsFetch);
              }, function () {
                posterGssvReq(url, methode, entetes, "");
                voirModule(url);
                return fetchOrigine.apply(window, argsFetch);
              }).then(function (reponse) {
                var cible = reponse.url || url;
                var status = reponse.status;
                var besoinComplet = estGssv(cible) || estStore(cible) || estLoginUser(cible) || estUserAuth(cible);
                var lecture = Promise.resolve("");
                try {
                  if (besoinComplet || !typeBinaire(reponse))
                    lecture = reponse.clone().text();
                } catch (e) {}
                lecture.then(function (texte) {
                  publierReponse(cible, methode, status, texte);
                  publierReseau(cible, methode, status, texte, "");
                }, function () {
                  publierReseau(cible, methode, status, "", "");
                });
                return reponse;
              }, function (err) {
                var msg = "";
                try { msg = String(err && err.message ? err.message : err); } catch (e) { msg = "rejet réseau"; }
                publierReseau(url, methode, 0, "", msg);
                throw err;
              });
            };
          }

          var openOrigine = XMLHttpRequest.prototype.open;
          var sendOrigine = XMLHttpRequest.prototype.send;
          var enteteOrigine = XMLHttpRequest.prototype.setRequestHeader;
          XMLHttpRequest.prototype.open = function (methode, url) {
            this.__collecteMethode = methode || "GET";
            try { this.__collecteUrl = new URL(String(url), location.href).href; }
            catch (e) { this.__collecteUrl = String(url); }
            this.__collecteEntetes = {};
            return openOrigine.apply(this, arguments);
          };
          XMLHttpRequest.prototype.setRequestHeader = function (nom, valeur) {
            try {
              if (!this.__collecteEntetes) this.__collecteEntetes = {};
              this.__collecteEntetes[String(nom)] = String(valeur);
            } catch (e) {}
            return enteteOrigine.apply(this, arguments);
          };
          XMLHttpRequest.prototype.send = function (corps) {
            var xhr = this;
            var url = xhr.__collecteUrl || "";
            var methode = xhr.__collecteMethode || "GET";
            var entetes = xhr.__collecteEntetes || {};
            var argsSend = arguments;
            var envoyer = function (texteCorps) {
              var applique = appliquerTokenFourni(url, methode, texteCorps);
              posterGssvReq(url, methode, entetes, applique.corps);
              voirModule(url);
              xhr.addEventListener("load", function () {
                var texte = "";
                try { texte = xhr.responseText || ""; } catch (e) {}
                publierReponse(url, methode, xhr.status, texte);
                publierReseau(url, methode, xhr.status, texte, "");
              });
              xhr.addEventListener("error", function () {
                publierReseau(url, methode, 0, "", "rejet réseau");
              });
              if (applique.remplace)
                return sendOrigine.call(xhr, applique.corps);
              return sendOrigine.apply(xhr, argsSend);
            };
            if (typeof corps === "string" || corps == null)
              return envoyer(corps == null ? "" : corps);
            return lireCorpsInit(corps).then(envoyer, function () { return envoyer(typeof corps === "string" ? corps : ""); });
          };
        })();
        """;

    public void Ouvrir()
    {
        _runId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        _profil = Path.GetFileNameWithoutExtension(_configuration.Chemin);
        var dossier = Path.Combine(Journal.Dossier, "analyse");
        Directory.CreateDirectory(dossier);
        var baseNom = "run-" + _runId + "-" + _profil;
        _cheminJsonl = Path.Combine(dossier, baseNom + ".jsonl");
        _cheminJson = Path.Combine(dossier, baseNom + ".json");
        _cheminTxt = Path.Combine(dossier, baseNom + ".txt");
        _flux = new FileStream(_cheminJsonl, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _ecrivain = new StreamWriter(_flux, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
            NewLine = "\n"
        };
    }


    public void Recevoir(string? message)
    {
        if (string.IsNullOrWhiteSpace(message) || Volatile.Read(ref _fini) != 0)
            return;

        JsonElement racine;
        try
        {
            using var document = JsonDocument.Parse(message);
            racine = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return;
        }

        if (racine.ValueKind == JsonValueKind.String)
        {
            try
            {
                using var document = JsonDocument.Parse(racine.GetString() ?? "");
                racine = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return;
            }
        }

        if (racine.ValueKind != JsonValueKind.Object)
            return;

        var type = LireTexte(racine, "type");
        switch (type)
        {
            case "debut":
                NoterDebut(LireTexte(racine, "ua"));
                break;
            case "nav":
                NoterNavigation(LireTexte(racine, "url"), LireTexte(racine, "ua"));
                break;
            case "adapter":
                NoterAdaptateur(LireTexte(racine, "module"));
                break;
            case "manette":
                Journal.Ecrire("MANETTE " + (LireTexte(racine, "evt") ?? "")
                    + " index=" + LireEntier(racine, "index")
                    + " id=" + (LireTexte(racine, "id") ?? "")
                    + " mapping=" + (LireTexte(racine, "mapping") ?? "")
                    + " boutons=" + LireEntier(racine, "boutons")
                    + " axes=" + LireEntier(racine, "axes"));
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "manette",
                    ["evt"] = LireTexte(racine, "evt"),
                    ["index"] = LireEntier(racine, "index"),
                    ["id"] = LireTexte(racine, "id"),
                    ["mapping"] = LireTexte(racine, "mapping"),
                    ["boutons"] = LireEntier(racine, "boutons"),
                    ["axes"] = LireEntier(racine, "axes")
                });
                break;
            case "gssv-req":
                NoterGssvRequete(racine);
                break;
            case "gssv-resp":
                NoterGssvReponse(racine);
                break;
            case "storepages":
                NoterStorepages(racine);
                break;
            case "xsts":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "xsts",
                    ["statut"] = LireEntier(racine, "status"),
                    ["reponse"] = Tronquer(LireTexte(racine, "body"), 1500)
                });
                break;
            case "stockage":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "stockage",
                    ["local"] = CopierTableau(racine, "local"),
                    ["session"] = CopierTableau(racine, "session")
                });
                break;
            case "stockage-jwt":
                var valeurJwt = LireTexte(racine, "valeur");
                if (!string.IsNullOrEmpty(valeurJwt) && string.IsNullOrEmpty(_jwtStockage))
                    _jwtStockage = valeurJwt;
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "stockage-jwt",
                    ["source"] = LireTexte(racine, "source"),
                    ["cle"] = LireTexte(racine, "cle"),
                    ["apercu"] = LireTexte(racine, "apercu")
                });
                break;
            case "msa-cache":
                var acces = LireTexte(racine, "acces");
                var refresh = LireTexte(racine, "refresh");
                var console = LireTexte(racine, "console");
                if (!string.IsNullOrEmpty(acces) && string.IsNullOrEmpty(_msaAcces))
                    _msaAcces = acces;
                if (!string.IsNullOrEmpty(refresh) && string.IsNullOrEmpty(_msaRefresh))
                    _msaRefresh = refresh;
                if (!string.IsNullOrEmpty(console) && string.IsNullOrEmpty(_msaConsole))
                    _msaConsole = console;
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "msa-cache",
                    ["acces_present"] = !string.IsNullOrEmpty(acces),
                    ["refresh_present"] = !string.IsNullOrEmpty(refresh),
                    ["console_present"] = !string.IsNullOrEmpty(console),
                    ["scope"] = LireTexte(racine, "scope")
                });
                break;
            case "idb":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "idb",
                    ["base"] = LireTexte(racine, "base"),
                    ["stores"] = CopierTableau(racine, "stores"),
                    ["cles"] = CopierTableau(racine, "cles")
                });
                break;
            case "idb-valeur":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "idb-valeur",
                    ["base"] = LireTexte(racine, "base"),
                    ["store"] = LireTexte(racine, "store"),
                    ["cle"] = LireTexte(racine, "cle"),
                    ["debut"] = LireTexte(racine, "debut")
                });
                break;
            case "user-auth":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "user-auth",
                    ["methode"] = LireTexte(racine, "methode"),
                    ["url"] = LireTexte(racine, "url"),
                    ["statut"] = LireEntier(racine, "status"),
                    ["corps"] = Tronquer(LireTexte(racine, "body"), 2000)
                });
                break;
            case "pont-tizen":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "pont-tizen",
                    ["tizen"] = LireTexte(racine, "tizen"),
                    ["avplay"] = LireTexte(racine, "avplay"),
                    ["b2bapis"] = LireTexte(racine, "b2bapis"),
                    ["webapis"] = LireTexte(racine, "webapis")
                });
                break;
            case "pont-appel":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "pont-appel",
                    ["chemin"] = LireTexte(racine, "chemin")
                });
                break;
            case "pont-exec":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "pont-exec",
                    ["chemin"] = LireTexte(racine, "chemin"),
                    ["args"] = LireTexte(racine, "args")
                });
                break;
            case "pont-resolu":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "pont-resolu",
                    ["chemin"] = LireTexte(racine, "chemin"),
                    ["valeur"] = LireTexte(racine, "valeur")
                });
                break;
            case "pont-service":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "pont-service",
                    ["appId"] = LireTexte(racine, "appId"),
                    ["heure"] = LireTexte(racine, "heure")
                });
                break;
            case "message-ui":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "message-ui",
                    ["texte"] = LireTexte(racine, "texte")
                });
                break;
            case "token-fourni":
                NoterTokenFourni();
                break;
            case "pont-etat":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "pont-etat",
                    ["tizen"] = LireTexte(racine, "tizen"),
                    ["avplay"] = LireTexte(racine, "avplay"),
                    ["remplace_par_page"] = racine.TryGetProperty("remplace_par_page", out var remplace)
                        && remplace.ValueKind == JsonValueKind.True,
                    ["guid_ua"] = racine.TryGetProperty("guid_ua", out var guid)
                        && guid.ValueKind == JsonValueKind.True
                });
                break;
            case "repli":
                EcrireEvenement(new JsonObject
                {
                    ["type"] = "repli",
                    ["vers"] = LireTexte(racine, "vers"),
                    ["declencheur"] = LireTexte(racine, "declencheur"),
                    ["pile"] = LireTexte(racine, "pile")
                });
                break;
            case "reseau":
                NoterReseau(racine, echec: false);
                break;
            case "reseau-echec":
                NoterReseau(racine, echec: true);
                break;
            case "arret-raison":
                NoterRaisonArret(LireTexte(racine, "raison"), LireTexte(racine, "raison"));
                break;
            case "erreur-item":
                var erreur = LireTexte(racine, "message");
                if (erreur.Length > 0)
                    _erreurs.Add(erreur);
                break;
        }
    }

    public async Task NoterBlocageAsync(CoreWebView2 coeur)
    {
        if (_blocageJournalise)
            return;

        var extrait = "";
        try
        {
            extrait = await PageWeb.TexteAsync(coeur.ExecuteScriptAsync, 500);
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Extrait du blocage formule");
        }

        _blocageJournalise = true;
        _blocageExtrait = extrait;
        _blocageDetecte = EstMessageBlocage(extrait);
        EcrireEvenement(new JsonObject
        {
            ["type"] = "blocage",
            ["detecte"] = _blocageDetecte,
            ["extrait"] = extrait
        });
    }

    public void TerminerSansPage()
    {
        TerminerAsync(null).GetAwaiter().GetResult();
    }

    public async Task TerminerAsync(CoreWebView2? coeur)
    {
        if (Interlocked.Exchange(ref _fini, 1) != 0)
            return;

        var url = _derniereUrl;
        ReleveVideos? releve = null;
        if (coeur is not null)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(coeur.Source))
                    url = coeur.Source;
                releve = await ReleveVideos.LireAsync(coeur);
                url = releve.Url;
            }
            catch (Exception ex)
            {
                Journal.Erreur(ex, "Relevé final des vidéos");
            }
        }

        var demarre = _diagnostic.LectureConfirmee(releve);
        if (_diagnostic.Etat == EtatFlux.AppareilRefuse)
        {
            _blocageDetecte = true;
            _blocageExtrait = "DeviceTypeNotAllowed";
        }
        _derniereUrl = url;
        var maintenant = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var duree = _debutMs == 0 ? 0 : maintenant - _debutMs;

        EcrireEvenement(new JsonObject
        {
            ["type"] = "flux",
            ["demarre"] = demarre,
            ["url_finale"] = url,
            ["videos"] = releve?.Videos.Length ?? 0
        });
        EcrireEvenement(new JsonObject
        {
            ["type"] = "blocage",
            ["detecte"] = _blocageDetecte,
            ["extrait"] = _blocageExtrait ?? ""
        });

        var items = new JsonArray();
        foreach (var erreur in _erreurs)
            items.Add(erreur);
        EcrireEvenement(new JsonObject
        {
            ["type"] = "erreurs",
            ["items"] = items
        });
        EcrireEvenement(new JsonObject
        {
            ["type"] = "arret",
            ["raison"] = _raisonArret
        });
        EcrireEvenement(new JsonObject
        {
            ["type"] = "fin",
            ["duree_ms"] = duree,
            ["url_finale"] = url
        });

        var synthese = new SyntheseLancement
        {
            run_id = _runId,
            profil = _profil,
            debut = _debutMs,
            lancement_url = _configuration.LancementUrl,
            ua_initial = _ua,
            navigations = _navigations.ToList(),
            lifecycle_adapter = _adaptateur,
            gssv = _gssv.ToList(),
            storepages_platform = _storepagesPlatform,
            classification_extraits = _extraits.ToList(),
            blocage_detecte = _blocageDetecte,
            blocage_extrait = _blocageExtrait,
            flux_demarre = demarre,
            url_finale = url,
            duree_ms = duree,
            erreurs = _erreurs.ToList()
        };

        File.WriteAllText(
            _cheminJson,
            JsonSerializer.Serialize(synthese, JsonIndente) + Environment.NewLine,
            new UTF8Encoding(false));
        EcrireFichierLisible();
        var dernier = Path.Combine(Path.GetDirectoryName(_cheminTxt) ?? Journal.Dossier, "DERNIER.txt");
        File.WriteAllText(dernier, Path.GetFullPath(_cheminTxt) + Environment.NewLine, new UTF8Encoding(false));
        AfficherConsole(Path.GetFullPath(_cheminTxt));

        lock (_verrou)
        {
            _ecrivain?.Dispose();
            _ecrivain = null;
            _flux = null;
        }
    }

    private void NoterDebut(string ua)
    {
        if (_debutEcrit)
            return;
        _debutEcrit = true;
        _ua = ua;
        _debutMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        EcrireEvenement(new JsonObject
        {
            ["type"] = "debut",
            ["profil"] = _profil,
            ["lancement_url"] = _configuration.LancementUrl,
            ["ua"] = ua
        });
    }

    private void NoterNavigation(string url, string ua)
    {
        if (url.Length == 0)
            return;
        _derniereUrl = url;
        if (ua.Length > 0 && _ua.Length == 0)
            _ua = ua;
        _navigations.Add(url);
        EcrireEvenement(new JsonObject
        {
            ["type"] = "nav",
            ["url"] = url,
            ["ua"] = ua
        });
    }

    private void NoterAdaptateur(string module)
    {
        if (module is not ("_TizenApplicationLifecycleAdaptor" or "_WindowsApplicationLifecycleAdaptor" or "autre"))
            return;
        if (_adaptateur == module)
            return;
        _adaptateur = module;
        EcrireEvenement(new JsonObject
        {
            ["type"] = "adapter",
            ["module"] = module
        });
    }

    private void NoterGssvRequete(JsonElement racine)
    {
        var methode = LireTexte(racine, "methode");
        var url = LireTexte(racine, "url");
        var corps = CorpsRequeteJournal(url, LireTexte(racine, "body"));
        var entetes = LireEntetes(racine, "headers");
        var ev = new JsonObject
        {
            ["type"] = "gssv-req",
            ["methode"] = methode,
            ["url"] = url,
            ["headers"] = VersObjet(entetes),
            ["body"] = corps
        };
        EcrireEvenement(ev);
        _gssv.Add(new GssvEntree
        {
            type = "gssv-req",
            methode = methode,
            url = url,
            headers = entetes,
            body = corps
        });
        NoterAppelant(null, entetes);
        if (EstLoginUser(url))
        {
            foreach (var entete in entetes)
            {
                if (entete.Key.Equals("x-ms-device-info", StringComparison.OrdinalIgnoreCase))
                {
                    _deviceInfo = entete.Value;
                    break;
                }
            }
        }
        if (EstLoginUser(url) && string.IsNullOrEmpty(_xbl3))
            CapturerXbl3(corps);
    }

    private void CapturerXbl3(string corps)
    {
        if (string.IsNullOrEmpty(corps))
            return;
        try
        {
            using var document = JsonDocument.Parse(corps);
            if (document.RootElement.TryGetProperty("token", out var jeton)
                && jeton.ValueKind == JsonValueKind.String)
            {
                var valeur = jeton.GetString() ?? "";
                if (valeur.StartsWith("XBL3.0", StringComparison.OrdinalIgnoreCase))
                    _xbl3 = valeur;
            }
        }
        catch (JsonException)
        {
        }
    }

    private void NoterGssvReponse(JsonElement racine)
    {
        var url = LireTexte(racine, "url");
        var status = LireEntier(racine, "status");
        var corps = CorpsReponseJournal(url, LireTexte(racine, "methode"), LireTexte(racine, "body"));
        EcrireEvenement(new JsonObject
        {
            ["type"] = "gssv-resp",
            ["url"] = url,
            ["status"] = status,
            ["body"] = corps
        });
        _gssv.Add(new GssvEntree
        {
            type = "gssv-resp",
            url = url,
            status = status,
            body = corps
        });
        if (status != 0 && status != 200)
            NoterRaisonArret(url, status.ToString(CultureInfo.InvariantCulture) + " " + url);
        ReleverClassification(corps);
        NoterServerTypes(url, corps);
        MemoriserLoginEtSonde(url, corps);
        NoterSessionApp(url, status, corps);
    }

    private void NoterStorepages(JsonElement racine)
    {
        var url = LireTexte(racine, "url");
        var client = LireTexte(racine, "client");
        var platform = LireTexte(racine, "platform");
        if (platform.Length > 0)
            _storepagesPlatform = platform;
        EcrireEvenement(new JsonObject
        {
            ["type"] = "storepages",
            ["url"] = url,
            ["client"] = client,
            ["platform"] = platform
        });
        NoterAppelant(client, null);
        ReleverClassification(LireTexte(racine, "body"));
    }

    private void NoterAppelant(string? client, Dictionary<string, string>? entetes)
    {
        var valeur = client ?? "";
        if (valeur.Length == 0 && entetes is not null)
        {
            foreach (var entete in entetes)
            {
                if (entete.Key.Equals("x-gssv-client", StringComparison.OrdinalIgnoreCase))
                {
                    valeur = entete.Value;
                    break;
                }
            }
        }

        EcrireEvenement(new JsonObject
        {
            ["type"] = "appelant",
            ["valeur"] = valeur
        });
    }

    private void NoterServerTypes(string url, string corps)
    {
        if (!EstLoginUser(url) || string.IsNullOrEmpty(corps))
            return;

        try
        {
            using var document = JsonDocument.Parse(corps);
            if (!EssayerChampServerTypes(document.RootElement, out var champ))
                return;
            EcrireEvenement(new JsonObject
            {
                ["type"] = "server-types",
                ["valeur"] = JsonNode.Parse(champ.GetRawText())
            });
        }
        catch (JsonException)
        {
        }
    }

    private void NoterReseau(JsonElement racine, bool echec)
    {
        var methode = LireTexte(racine, "methode");
        var url = LireTexte(racine, "url");
        var status = LireEntier(racine, "status");
        var corps = Tronquer(LireTexte(racine, "body"), CorpsReseau);
        var message = LireTexte(racine, "message");
        var ev = new JsonObject
        {
            ["type"] = echec ? "reseau-echec" : "reseau",
            ["methode"] = methode,
            ["url"] = url,
            ["status"] = status,
            ["body"] = corps
        };
        if (message.Length > 0)
            ev["message"] = message;
        EcrireEvenement(ev);
        if (echec)
            NoterRaisonArret(url, message.Length > 0 ? message : status.ToString(CultureInfo.InvariantCulture) + " " + methode + " " + url);
        else if (status != 0 && status != 200)
            NoterRaisonArret(url, status.ToString(CultureInfo.InvariantCulture) + " " + methode + " " + url);
    }

    private void NoterRaisonArret(string url, string raison)
    {
        if (string.IsNullOrEmpty(raison))
            return;
        if (EstHoteIgnoreArret(url) || EstHoteIgnoreArret(raison))
            return;
        _raisonArret = raison;
    }

    private static bool EstHoteIgnoreArret(string texte) =>
        !string.IsNullOrEmpty(texte)
        && texte.Contains("browser.events.data.microsoft.com", StringComparison.OrdinalIgnoreCase);

    private static bool EstLoginOuTitles(string url) =>
        url.Contains("/v2/login/user", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/v2/titles", StringComparison.OrdinalIgnoreCase);

    private static bool EstLoginUser(string url) =>
        url.Contains("/v2/login/user", StringComparison.OrdinalIgnoreCase);

    private static bool EstV5Sessions(string url) =>
        url.Contains("/v5/sessions", StringComparison.OrdinalIgnoreCase);

    private void NoterSessionApp(string url, int status, string corps)
    {
        if (!EstV5Sessions(url))
            return;
        _diagnostic.NoterReponseSession(status, corps);
        EcrireEvenement(new JsonObject
        {
            ["type"] = "session-app",
            ["statut"] = status,
            ["reponse"] = Tronquer(corps ?? "", 2000)
        });
    }

    private void MemoriserLoginEtSonde(string url, string corps)
    {
        if (!EstLoginUser(url) || string.IsNullOrEmpty(corps))
            return;

        try
        {
            using var document = JsonDocument.Parse(corps);
            var racine = document.RootElement;
            if (racine.TryGetProperty("gsToken", out var jeton))
                _gsToken = jeton.GetString() ?? _gsToken;
            ExtraireRegion(racine);
            JournaliserGsToken(_gsToken ?? "");
        }
        catch (JsonException)
        {
        }
    }

    private void ExtraireRegion(JsonElement racine)
    {
        if (!racine.TryGetProperty("offeringSettings", out var offering)
            || !offering.TryGetProperty("regions", out var regions)
            || regions.ValueKind != JsonValueKind.Array)
            return;

        JsonElement? defaut = null;
        JsonElement? weu = null;
        foreach (var region in regions.EnumerateArray())
        {
            var nom = region.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var baseUri = region.TryGetProperty("baseUri", out var b) ? b.GetString() ?? "" : "";
            var estDefaut = region.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True;
            if (estDefaut)
                defaut = region;
            if (nom.Equals("WESTEUROPE", StringComparison.OrdinalIgnoreCase)
                || baseUri.Contains("weu.", StringComparison.OrdinalIgnoreCase))
                weu = region;
        }

        var choisi = defaut ?? weu;
        if (choisi is not JsonElement c)
            return;
        if (c.TryGetProperty("name", out var nomChoisi))
            _nomRegion = nomChoisi.GetString() ?? _nomRegion;
        if (c.TryGetProperty("baseUri", out var uriChoisie))
            _baseUri = (uriChoisie.GetString() ?? "").TrimEnd('/');
    }

    /// <summary>Journalise une seule fois l'usage du xsts_token du profil sur login/user.</summary>
    public void NoterTokenFourni()
    {
        if (Interlocked.Exchange(ref _tokenFourniJournalise, 1) != 0)
            return;
        EcrireEvenement(new JsonObject
        {
            ["type"] = "token-fourni",
            ["utilise"] = true
        });
    }

    private void JournaliserGsToken(string jwt)
    {
        var (claims, present) = DecoderClaims(jwt);
        var devicetype = "";
        if (claims is JsonObject objet)
        {
            foreach (var paire in objet)
            {
                if (paire.Key.Equals("devicetype", StringComparison.OrdinalIgnoreCase))
                {
                    devicetype = paire.Value?.ToString() ?? "";
                    break;
                }
            }
        }

        EcrireEvenement(new JsonObject
        {
            ["type"] = "gstoken",
            ["devicetype_present"] = present,
            ["devicetype"] = devicetype,
            ["claims"] = claims
        });
    }

    private static (JsonNode? claims, bool deviceType) DecoderClaims(string jwt)
    {
        if (string.IsNullOrEmpty(jwt))
            return (null, false);
        var parts = jwt.Split('.');
        if (parts.Length < 2)
            return (null, false);
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            switch (payload.Length % 4)
            {
                case 2: payload += "=="; break;
                case 3: payload += "="; break;
            }
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            var node = JsonNode.Parse(json);
            var present = false;
            if (node is JsonObject objet)
            {
                foreach (var paire in objet)
                {
                    if (paire.Key.Equals("devicetype", StringComparison.OrdinalIgnoreCase))
                    {
                        present = true;
                        break;
                    }
                }
            }
            return (node, present);
        }
        catch (Exception)
        {
            return (null, false);
        }
    }


    private static bool EssayerChampServerTypes(JsonElement racine, out JsonElement champ)
    {
        if (racine.TryGetProperty("selectableServerTypes", out champ))
            return true;
        if (racine.TryGetProperty("offeringSettings", out var offering)
            && offering.ValueKind == JsonValueKind.Object
            && offering.TryGetProperty("selectableServerTypes", out champ))
            return true;
        champ = default;
        return false;
    }

    private static string CorpsRequeteJournal(string url, string corps) =>
        EstLoginOuTitles(url) ? corps : Tronquer(corps, CorpsRequete);

    private static string CorpsReponseJournal(string url, string methode, string corps)
    {
        if (EstLoginUser(url))
            return corps;
        return Tronquer(corps, LimiteCorpsReponse(url, methode));
    }

    private static int LimiteCorpsReponse(string url, string methode)
    {
        if (methode.Equals("POST", StringComparison.OrdinalIgnoreCase)
            && url.Contains("/v2/titles", StringComparison.OrdinalIgnoreCase))
            return CorpsReponseLong;
        return CorpsReponse;
    }

    private static bool EstMessageBlocage(string texte)
    {
        if (string.IsNullOrEmpty(texte))
            return false;
        string[] phrases =
        [
            "pas possible",
            "only available on XBOX console",
            "mise à niveau",
            "abonnement requis"
        ];
        foreach (var phrase in phrases)
        {
            if (texte.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void ReleverClassification(string texte)
    {
        if (texte.Length == 0)
            return;

        var nouveaux = new JsonArray();
        foreach (Match correspondance in MarquesClassification().Matches(texte))
        {
            var debut = Math.Max(0, correspondance.Index - 60);
            var fin = Math.Min(texte.Length, correspondance.Index + correspondance.Length + 60);
            var extrait = texte[debut..fin];
            if (_extraits.Contains(extrait))
                continue;
            _extraits.Add(extrait);
            nouveaux.Add(extrait);
        }

        if (nouveaux.Count == 0)
            return;

        EcrireEvenement(new JsonObject
        {
            ["type"] = "classification",
            ["extraits"] = nouveaux
        });
    }

    private void EcrireEvenement(JsonObject evenement)
    {
        evenement["t"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var memoire = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memoire, EcritureLigne))
            evenement.WriteTo(writer);
        var ligne = Encoding.UTF8.GetString(memoire.ToArray());
        lock (_verrou)
        {
            _evenements.Add(evenement);
            if (_ecrivain is null)
                return;
            _ecrivain.WriteLine(ligne);
            _ecrivain.Flush();
            _flux?.Flush(true);
        }
    }

    private void EcrireFichierLisible()
    {
        List<JsonObject> copie;
        lock (_verrou)
            copie = _evenements.ToList();

        var sb = new StringBuilder();
        foreach (var evenement in copie)
            FormaterLisible(sb, evenement);
        File.WriteAllText(_cheminTxt, sb.ToString(), new UTF8Encoding(false));
    }

    private static void FormaterLisible(StringBuilder sb, JsonObject evenement)
    {
        var type = TexteNoeud(evenement["type"]);
        var t = 0L;
        if (evenement["t"] is JsonValue horloge)
            horloge.TryGetValue(out t);
        var instant = DateTimeOffset.FromUnixTimeMilliseconds(t).ToLocalTime().DateTime;
        sb.Append('[').Append(instant.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append("] ")
            .Append(type.ToUpperInvariant()).Append("  ").Append(DetailLisible(type, evenement)).Append('\n');

        if (evenement["headers"] is JsonObject entetes)
        {
            foreach (var entete in entetes)
                sb.Append("    ").Append(entete.Key).Append(": ").Append(TexteNoeud(entete.Value)).Append('\n');
        }

        AjouterBloc(sb, "body", TexteNoeud(evenement["body"]));
        AjouterBloc(sb, "args", TexteNoeud(evenement["args"]));
        AjouterBloc(sb, "claims", TexteNoeud(evenement["claims"]));
        AjouterBloc(sb, "reponse", TexteNoeud(evenement["reponse"]));
        AjouterBloc(sb, "corps", TexteNoeud(evenement["corps"]));
        AjouterBloc(sb, "extrait", TexteNoeud(evenement["extrait"]));
        AjouterBloc(sb, "pile", TexteNoeud(evenement["pile"]));
        if (evenement["items"] is JsonArray items && items.Count > 0)
        {
            sb.Append("    items:\n");
            foreach (var item in items)
                AjouterLignes(sb, TexteNoeud(item));
        }
        if (evenement["extraits"] is JsonArray extraits && extraits.Count > 0)
        {
            sb.Append("    extraits:\n");
            foreach (var extra in extraits)
                AjouterLignes(sb, TexteNoeud(extra));
        }
        if (evenement["stores"] is JsonArray stores && stores.Count > 0)
        {
            sb.Append("    stores:\n");
            foreach (var store in stores)
                AjouterLignes(sb, TexteNoeud(store));
        }
        if (evenement["cles"] is JsonArray cles && cles.Count > 0)
        {
            sb.Append("    cles:\n");
            foreach (var cle in cles)
                AjouterLignes(sb, TexteNoeud(cle));
        }
    }

    private static string DetailLisible(string type, JsonObject evenement)
    {
        return type switch
        {
            "debut" => TexteNoeud(evenement["profil"]) + "  " + TexteNoeud(evenement["ua"]),
            "nav" => TexteNoeud(evenement["url"]),
            "adapter" => TexteNoeud(evenement["module"]),
            "gssv-req" => TexteNoeud(evenement["methode"]) + " " + TexteNoeud(evenement["url"]),
            "gssv-resp" => TexteNoeud(evenement["status"]) + " " + TexteNoeud(evenement["url"]),
            "storepages" => TexteNoeud(evenement["url"]) + "  client=" + TexteNoeud(evenement["client"]) + "  platform=" + TexteNoeud(evenement["platform"]),
            "pont-tizen" => "tizen=" + TexteNoeud(evenement["tizen"]) + " avplay=" + TexteNoeud(evenement["avplay"]) + " b2bapis=" + TexteNoeud(evenement["b2bapis"]) + " webapis=" + TexteNoeud(evenement["webapis"]),
            "pont-appel" => TexteNoeud(evenement["chemin"]),
            "pont-exec" => TexteNoeud(evenement["chemin"]),
            "pont-resolu" => TexteNoeud(evenement["chemin"]) + "  => " + TexteNoeud(evenement["valeur"]),
            "pont-service" => "appId=" + TexteNoeud(evenement["appId"]) + " heure=" + TexteNoeud(evenement["heure"]),
            "message-ui" => TexteNoeud(evenement["texte"]),
            "pont-etat" => "tizen=" + TexteNoeud(evenement["tizen"]) + " avplay=" + TexteNoeud(evenement["avplay"]) + " remplace_par_page=" + TexteNoeud(evenement["remplace_par_page"]) + " guid_ua=" + TexteNoeud(evenement["guid_ua"]),
            "server-types" => TexteNoeud(evenement["valeur"]),
            "appelant" => TexteNoeud(evenement["valeur"]),
            "gstoken" => "devicetype_present=" + TexteNoeud(evenement["devicetype_present"])
                + " devicetype=" + TexteNoeud(evenement["devicetype"]),
            "token-fourni" => "utilise=" + TexteNoeud(evenement["utilise"]),
            "session-essai" => "variante=" + TexteNoeud(evenement["variante"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "session-app" => "statut=" + TexteNoeud(evenement["statut"]),
            "device-auth" => "statut=" + TexteNoeud(evenement["statut"]),
            "device-auth-empreinte" => "identiques=" + TexteNoeud(evenement["identiques"]) + " avant=" + TexteNoeud(evenement["sha256_avant"]) + " apres=" + TexteNoeud(evenement["sha256_apres"]),
            "device-auth-horloge" => "heure_utc=" + TexteNoeud(evenement["heure_utc"]) + " windows_timestamp=" + TexteNoeud(evenement["windows_timestamp"]) + " ecart_ms=" + TexteNoeud(evenement["ecart_ms"]),
            "device-auth-entetes" => "",
            "device-type-essai" => "valeur=" + TexteNoeud(evenement["valeur"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "device-console-essai" => "valeur=" + TexteNoeud(evenement["valeur"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "session-deviceinfo" => "variante=" + TexteNoeud(evenement["variante"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "session-champ" => "variante=" + TexteNoeud(evenement["variante"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "login-offering" => "offeringId=" + TexteNoeud(evenement["offeringId"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "gstoken-offering" => "offeringId=" + TexteNoeud(evenement["offeringId"]) + " devicetype=" + TexteNoeud(evenement["devicetype"]) + " devicetype_present=" + TexteNoeud(evenement["devicetype_present"]),
            "login-xgpuconsole" => "statut=" + TexteNoeud(evenement["statut"]),
            "gstoken-xgpuconsole" => "devicetype_present=" + TexteNoeud(evenement["devicetype_present"]),
            "titles-xgpuconsole" => "statut=" + TexteNoeud(evenement["statut"]),
            "xsts" => "source=" + TexteNoeud(evenement["source"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "xsts-claims" => "source=" + TexteNoeud(evenement["source"]) + " devicetype=" + TexteNoeud(evenement["devicetype"]),
            "login-user-appareil" => "statut=" + TexteNoeud(evenement["statut"]),
            "gstoken-appareil" => "devicetype_present=" + TexteNoeud(evenement["devicetype_present"]),
            "login-user-deviceinfo" => "variante=" + TexteNoeud(evenement["variante"])
                + " statut=" + TexteNoeud(evenement["statut"])
                + " devicetype_present=" + TexteNoeud(evenement["devicetype_present"])
                + " devicetype=" + TexteNoeud(evenement["devicetype"]),
            "stockage" => "local=" + (evenement["local"] is JsonArray la ? la.Count : 0) + " session=" + (evenement["session"] is JsonArray sa ? sa.Count : 0),
            "stockage-jwt" => "source=" + TexteNoeud(evenement["source"]) + " cle=" + TexteNoeud(evenement["cle"]) + " apercu=" + TexteNoeud(evenement["apercu"]),
            "idb" => "base=" + TexteNoeud(evenement["base"]) + " stores=" + (evenement["stores"] is JsonArray ia ? ia.Count : 0) + " cles=" + (evenement["cles"] is JsonArray ica ? ica.Count : 0),
            "idb-valeur" => "base=" + TexteNoeud(evenement["base"]) + " store=" + TexteNoeud(evenement["store"]) + " cle=" + TexteNoeud(evenement["cle"]) + " debut=" + TexteNoeud(evenement["debut"]),
            "user-auth" => (evenement["url"] is not null
                ? "statut=" + TexteNoeud(evenement["statut"]) + " " + TexteNoeud(evenement["methode"]) + " " + TexteNoeud(evenement["url"])
                : "voie=" + TexteNoeud(evenement["voie"]) + " statut=" + TexteNoeud(evenement["statut"])),
            "msa-token" => "voie=" + TexteNoeud(evenement["voie"]) + " origin=" + TexteNoeud(evenement["origin"]) + " scope=" + TexteNoeud(evenement["scope"]) + " statut=" + TexteNoeud(evenement["statut"]),
            "msa-cache" => "acces=" + TexteNoeud(evenement["acces_present"]) + " refresh=" + TexteNoeud(evenement["refresh_present"]) + " console=" + TexteNoeud(evenement["console_present"]) + " scope=" + TexteNoeud(evenement["scope"]),
            "repli" => TexteNoeud(evenement["declencheur"]) + "  " + TexteNoeud(evenement["vers"]),
            "reseau" or "reseau-echec" => TexteNoeud(evenement["methode"]) + " " + TexteNoeud(evenement["status"]) + " " + TexteNoeud(evenement["url"]),
            "arret" => TexteNoeud(evenement["raison"]),
            "classification" => "",
            "blocage" => "detecte=" + TexteNoeud(evenement["detecte"]),
            "flux" => "demarre=" + TexteNoeud(evenement["demarre"]) + " videos=" + TexteNoeud(evenement["videos"]) + "  " + TexteNoeud(evenement["url_finale"]),
            "erreurs" => "",
            "fin" => "duree_ms=" + TexteNoeud(evenement["duree_ms"]) + "  " + TexteNoeud(evenement["url_finale"]),
            _ => TexteNoeud(evenement["url"])
        };
    }

    private static void AjouterBloc(StringBuilder sb, string titre, string texte)
    {
        if (texte.Length == 0)
            return;
        sb.Append("    ").Append(titre).Append(":\n");
        AjouterLignes(sb, texte);
    }

    private static void AjouterLignes(StringBuilder sb, string texte)
    {
        foreach (var ligne in texte.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            sb.Append("        ").Append(ligne).Append('\n');
    }

    private static string TexteNoeud(JsonNode? noeud)
    {
        if (noeud is null)
            return "";
        if (noeud is JsonValue valeur)
        {
            if (valeur.TryGetValue<string>(out var texte))
                return texte;
            if (valeur.TryGetValue<bool>(out var drapeau))
                return drapeau ? "true" : "false";
            if (valeur.TryGetValue<long>(out var entier))
                return entier.ToString(CultureInfo.InvariantCulture);
            if (valeur.TryGetValue<double>(out var nombre))
                return nombre.ToString(CultureInfo.InvariantCulture);
        }
        return noeud.ToString() ?? "";
    }

    private static Dictionary<string, string> LireEntetes(JsonElement racine, string champ)
    {
        var entetes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!racine.TryGetProperty(champ, out var valeur) || valeur.ValueKind != JsonValueKind.Object)
            return entetes;
        foreach (var propriete in valeur.EnumerateObject())
        {
            entetes[propriete.Name] = propriete.Value.ValueKind == JsonValueKind.String
                ? propriete.Value.GetString() ?? ""
                : propriete.Value.GetRawText();
        }
        return entetes;
    }

    private static JsonObject VersObjet(Dictionary<string, string> entetes)
    {
        var objet = new JsonObject();
        foreach (var entete in entetes)
            objet[entete.Key] = entete.Value;
        return objet;
    }

    private sealed class GssvEntree
    {
        public string type { get; set; } = "";
        public string? methode { get; set; }
        public string url { get; set; } = "";
        public int? status { get; set; }
        public Dictionary<string, string>? headers { get; set; }
        public string? body { get; set; }
    }

    private sealed class SyntheseLancement
    {
        public string run_id { get; set; } = "";
        public string profil { get; set; } = "";
        public long debut { get; set; }
        public string lancement_url { get; set; } = "";
        public string ua_initial { get; set; } = "";
        public List<string> navigations { get; set; } = new();
        public string? lifecycle_adapter { get; set; }
        public List<GssvEntree> gssv { get; set; } = new();
        public string? storepages_platform { get; set; }
        public List<string> classification_extraits { get; set; } = new();
        public bool blocage_detecte { get; set; }
        public string? blocage_extrait { get; set; }
        public bool flux_demarre { get; set; }
        public string url_finale { get; set; } = "";
        public long duree_ms { get; set; }
        public List<string> erreurs { get; set; } = new();
    }

    private static string LireTexte(JsonElement racine, string champ)
    {
        if (!racine.TryGetProperty(champ, out var valeur))
            return "";
        return valeur.ValueKind == JsonValueKind.String ? valeur.GetString() ?? "" : valeur.GetRawText();
    }

    private static int LireEntier(JsonElement racine, string champ)
    {
        if (!racine.TryGetProperty(champ, out var valeur))
            return 0;
        return valeur.TryGetInt32(out var nombre) ? nombre : 0;
    }

    private static string Tronquer(string texte, int max)
    {
        return texte.Length <= max ? texte : texte[..max];
    }

    private static JsonArray CopierTableau(JsonElement racine, string champ)
    {
        var tableau = new JsonArray();
        if (!racine.TryGetProperty(champ, out var valeur) || valeur.ValueKind != JsonValueKind.Array)
            return tableau;
        foreach (var element in valeur.EnumerateArray())
            tableau.Add(JsonNode.Parse(element.GetRawText()));
        return tableau;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private static void AfficherConsole(string chemin)
    {
        try
        {
            AttachConsole(-1);
            Console.Out.WriteLine(chemin);
            Console.Out.Flush();
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Affichage du chemin de synthèse");
        }
    }
}

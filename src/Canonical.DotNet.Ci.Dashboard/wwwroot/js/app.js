// Theme toggle and mobile drawer. Static SSR: re-wire after Blazor enhanced navigation.
(function () {
  var KEY = "theme-preference";

  function applyTheme() {
    var saved = localStorage.getItem(KEY);
    var dark = saved ? saved === "dark" : matchMedia("(prefers-color-scheme: dark)").matches;
    if (document.body.classList.contains("is-dark") !== dark) document.body.classList.toggle("is-dark", dark);
    document.querySelectorAll(".js-theme-toggle").forEach(function (b) {
      b.setAttribute("aria-pressed", dark ? "true" : "false");
    });
  }

  function wire() {
    applyTheme();
    document.querySelectorAll(".js-menu-toggle").forEach(function (btn) {
      btn.onclick = function (e) {
        e.preventDefault();
        document.querySelector(".l-navigation").classList.toggle("is-collapsed");
      };
    });
    document.querySelectorAll(".js-theme-toggle").forEach(function (btn) {
      btn.onclick = function () {
        localStorage.setItem(KEY, document.body.classList.contains("is-dark") ? "light" : "dark");
        applyTheme();
        document.dispatchEvent(new Event("themechange"));
      };
    });
  }

  wire();
  // Enhanced navigation resets <body class> to the server's markup; put the theme back.
  new MutationObserver(applyTheme).observe(document.body, { attributes: true, attributeFilter: ["class"] });
  document.addEventListener("DOMContentLoaded", function () {
    if (window.Blazor) Blazor.addEventListener("enhancedload", wire);
  });
})();

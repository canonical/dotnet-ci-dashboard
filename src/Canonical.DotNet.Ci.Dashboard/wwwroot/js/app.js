// Dark mode (Vanilla's body.is-dark theme) and the mobile navigation drawer.
(function () {
  function applyTheme() {
    document.body.classList.toggle("is-dark", localStorage.getItem("theme-preference") === "dark");
  }

  document.addEventListener("click", function (e) {
    if (e.target.closest(".js-theme-toggle")) {
      var dark = !document.body.classList.contains("is-dark");
      localStorage.setItem("theme-preference", dark ? "dark" : "light");
      applyTheme();
    } else if (e.target.closest(".js-menu-toggle")) {
      e.preventDefault();
      document.querySelector(".l-navigation").classList.toggle("is-collapsed");
    }
  });

  applyTheme();
  // Blazor's enhanced navigation re-renders <body> from the server, so re-apply after each page change.
  document.addEventListener("DOMContentLoaded", function () {
    if (window.Blazor) Blazor.addEventListener("enhancedload", applyTheme);
  });
})();

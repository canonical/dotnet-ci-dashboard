// Runs synchronously at the top of <body>, before first paint, so dark mode does not flash light.
// No saved choice: follow the OS setting.
if ((localStorage.getItem("theme-preference") || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light")) === "dark")
  document.body.classList.add("is-dark");

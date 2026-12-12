// Runs synchronously at the top of <body>, before first paint, so dark mode does not flash light.
if (localStorage.getItem("theme-preference") === "dark") document.body.classList.add("is-dark");

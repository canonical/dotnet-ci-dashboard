// Theme management functions
window.setTheme = (theme) => {
    if (theme === 'dark') {
        document.documentElement.classList.add('dark');
        document.documentElement.setAttribute('data-theme', 'dark');
    } else {
        document.documentElement.classList.remove('dark');
        document.documentElement.setAttribute('data-theme', 'light');
    }
};

window.getThemePreference = () => {
    const savedTheme = localStorage.getItem('theme-preference');
    if (savedTheme) {
        return savedTheme === 'dark';
    }
    // Default to light mode
    return false;
};

window.setThemePreference = (isDark) => {
    localStorage.setItem('theme-preference', isDark ? 'dark' : 'light');
};

// Apply theme immediately on page load
(function() {
    const isDark = window.getThemePreference();
    window.setTheme(isDark ? 'dark' : 'light');
})();

// Theme persistence. The class is set on <html> and <body> so every page (and MudBlazor popovers) inherit the dark tokens.
window.apTheme = {
    KEY: "ap-theme",
    get() {
        try { return localStorage.getItem(this.KEY) === "dark"; } catch { return false; }
    },
    set(dark) {
        document.documentElement.classList.toggle("dark", dark);
        document.body.classList.toggle("dark", dark);
        try { localStorage.setItem(this.KEY, dark ? "dark" : "light"); } catch { }
    }
};

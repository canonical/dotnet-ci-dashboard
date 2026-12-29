// Charts from <script type="application/json" data-chart="{target id}" data-y="{y-axis title}"> elements
// (pipeline history, trends).
// Loaded globally because enhanced navigation does not run page-level scripts;
// Plotly itself is only fetched when a page actually has a chart.
(function () {
  var PLOTLY = "https://cdn.plot.ly/plotly-2.35.2.min.js";
  // SRI: curl -s $PLOTLY | openssl dgst -sha384 -binary | base64 (update together with the version).
  var PLOTLY_SRI = "sha384-cCVCZkAjYNxaYKbM8lsArLznDF/SvMFr1jcZrvOpSTCa0W40ZAdLzHCEulnUa5i7";
  var loading = false;

  function unavailable() {
    var notice = document.getElementById("chart-unavailable");
    if (notice) notice.hidden = false;
  }

  function draw() {
    var charts = document.querySelectorAll("script[data-chart]");
    if (!charts.length) return;
    if (!window.Plotly) {
      if (loading) return;
      loading = true;
      var s = document.createElement("script");
      s.src = PLOTLY;
      s.integrity = PLOTLY_SRI;
      s.crossOrigin = "anonymous";
      s.charset = "utf-8";
      s.onload = function () { loading = false; draw(); };
      s.onerror = function () { loading = false; unavailable(); };
      document.head.appendChild(s);
      return;
    }
    var dark = document.body.classList.contains("is-dark");
    var fg = dark ? "#fff" : "#000";
    var grid = dark ? "#444" : "#ddd";
    charts.forEach(function (data) {
      var chart = document.getElementById(data.dataset.chart);
      if (!chart) return;
      var traces = JSON.parse(data.textContent).map(function (s) {
        return { name: s.name, x: s.x, y: s.y, mode: "lines+markers", type: "scatter" };
      });
      Plotly.newPlot(chart, traces, {
        margin: { t: 16, r: 16, b: 48, l: 56 },
        paper_bgcolor: "rgba(0,0,0,0)",
        plot_bgcolor: "rgba(0,0,0,0)",
        font: { family: "Ubuntu, sans-serif", color: fg },
        yaxis: { title: { text: data.dataset.y }, rangemode: "tozero", gridcolor: grid },
        xaxis: { gridcolor: grid },
        legend: { orientation: "h" },
      }, { responsive: true, displaylogo: false });
    });
  }

  document.addEventListener("themechange", draw);
  document.addEventListener("DOMContentLoaded", function () {
    draw();
    if (window.Blazor) Blazor.addEventListener("enhancedload", draw);
  });
})();

using System.Net.Http.Headers;
using Canonical.DotNet.Ci.Dashboard.Components;
using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();
builder.Services.AddMemoryCache();
builder.Services.AddHealthChecks();
builder.Services.Configure<DashboardSettings>(builder.Configuration.GetSection("Dashboard"));

var token = builder.Configuration["GitHub:Token"];
builder.Services.AddHttpClient<GitHubClient>(c =>
{
    c.BaseAddress = new Uri("https://api.github.com/");
    c.DefaultRequestHeaders.UserAgent.ParseAdd("DotNet-CI-Dashboard");
    c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    if (!string.IsNullOrEmpty(token))
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
});
builder.Services.AddHttpClient<SnapStoreService>(c =>
{
    c.BaseAddress = new Uri("https://api.snapcraft.io/");
    c.DefaultRequestHeaders.UserAgent.ParseAdd("DotNet-CI-Dashboard"); // required by the store
    c.DefaultRequestHeaders.Add("Snap-Device-Series", "16");
});
builder.Services.AddScoped<PipelineService>();

// TLS ends at the ingress; trust its X-Forwarded-* headers.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

if (string.IsNullOrEmpty(token))
    app.Logger.LogWarning("No GitHub:Token configured; GitHub API calls are limited to 60 requests/hour");
if (!UbuntuReleases.Available)
    app.Logger.LogWarning("/usr/share/distro-info/ubuntu.csv not found (install distro-info-data); VMR artifacts will not be matched");

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapHealthChecks("/healthz");
app.MapStaticAssets();
app.MapRazorComponents<App>();

app.Run();

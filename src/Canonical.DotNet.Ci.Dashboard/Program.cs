using Canonical.DotNet.Ci.Dashboard.Components;
using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();
builder.Services.AddMemoryCache();
builder.Services.AddHealthChecks();

builder.Services.AddOptions<DashboardOptions>().Bind(builder.Configuration.GetSection("Dashboard")).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<DashboardOptions>, DashboardOptionsValidator>();
builder.Services.AddSingleton(new UbuntuReleases());

var token = builder.Configuration["GitHub:Token"];
builder.Services.AddHttpClient<GitHubClient>(c =>
{
    c.BaseAddress = new Uri("https://api.github.com/");
    c.DefaultRequestHeaders.UserAgent.ParseAdd("canonical-dotnet-ci-dashboard");
    c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    if (!string.IsNullOrEmpty(token)) c.DefaultRequestHeaders.Authorization = new("Bearer", token);
});
builder.Services.AddHttpClient<SnapService>(c =>
{
    c.BaseAddress = new Uri("https://api.snapcraft.io/");
    c.DefaultRequestHeaders.UserAgent.ParseAdd("canonical-dotnet-ci-dashboard"); // the store rejects requests without one
    c.DefaultRequestHeaders.Add("Snap-Device-Series", "16");
});
// aka.ms buildinfo, builds.dotnet.microsoft.com and Launchpad: no Snap Store headers.
builder.Services.AddHttpClient("public", c => c.DefaultRequestHeaders.UserAgent.ParseAdd("canonical-dotnet-ci-dashboard"));
builder.Services.AddScoped<PipelineService>();
builder.Services.AddScoped<LaunchpadService>();
builder.Services.AddHostedService<WarmupService>();
builder.Services.AddSingleton<SnapshotStore>();
builder.Services.AddHostedService<SnapshotCollector>();

// Behind the ingress: trust X-Forwarded-* from any proxy (restrict KnownProxies when deploying).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

if (string.IsNullOrEmpty(token))
    app.Logger.LogWarning("GitHub__Token is not set: GitHub API calls are limited to 60/hour");
if (!app.Services.GetRequiredService<UbuntuReleases>().Available)
    app.Logger.LogWarning("{Path} not found (install distro-info-data): releases stay numeric, VMR artifacts will not match and /ubuntu shows every manifest series", UbuntuReleases.DefaultPath);

app.UseForwardedHeaders();
// Hosts: Vanilla CSS, its fonts and images (assets.ubuntu.com) and Plotly (history.js). Inline styles come from Plotly and Blazor.
app.Use((ctx, next) =>
{
    ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' https://cdn.plot.ly; "
        + "style-src 'self' 'unsafe-inline' https://assets.ubuntu.com; img-src 'self' data: https://assets.ubuntu.com; "
        + "font-src https://assets.ubuntu.com; connect-src 'self'";
    return next();
});
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapHealthChecks("/healthz");
app.MapStaticAssets();

// Old routes from the Bootstrap version, kept for bookmarks.
foreach (var (from, to) in new[]
{
    ("/vmr-daily", "/pipelines/vmr"),
    ("/netcoredbg-snap", "/snaps/netcoredbg"), ("/netcoredbg-snap/history", "/snaps/netcoredbg/history"),
    ("/msbuild-viewer-snap", "/snaps/msbuild-structured-log-viewer"), ("/msbuild-viewer-snap/history", "/snaps/msbuild-structured-log-viewer/history"),
})
    app.MapGet(from, () => Results.Redirect(to, permanent: true));

app.MapRazorComponents<App>();

app.Run();

public partial class Program;

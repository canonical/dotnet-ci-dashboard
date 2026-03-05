using System.Net.Sockets;
using Canonical.DotNet.Ci.Dashboard.Components;
using Canonical.DotNet.Ci.Dashboard.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Configure GitHub settings
builder.Services.Configure<GitHubSettings>(
    builder.Configuration.GetSection("GitHub"));

// Register HttpClient for GitHub API
builder.Services.AddHttpClient<GitHubActionsService>();
builder.Services.AddHttpClient<GitHubReposService>();

// Register HttpClient for Snap Store API (Unix domain socket)
builder.Services.AddHttpClient("SnapStore", client =>
{
    client.BaseAddress = new Uri("http://localhost");
})
.ConfigurePrimaryHttpMessageHandler(() =>
{
    return new SocketsHttpHandler
    {
        ConnectCallback = async (context, cancellationToken) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var endpoint = new UnixDomainSocketEndPoint("/run/snapd.socket");
            await socket.ConnectAsync(endpoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
    };
});

// Register other services
builder.Services.AddScoped<SnapStoreService>();
builder.Services.AddScoped<NetCoreDbgService>();
builder.Services.AddScoped<MSBuildViewerService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

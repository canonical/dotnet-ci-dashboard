using Canonical.DotNet.Ci.Dashboard.Components.Shared;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class SignalChipTests
{
    [Theory]
    [InlineData(Signal.Ok, "p-chip--positive")]
    [InlineData(Signal.Info, "p-chip--information")]
    [InlineData(Signal.Warn, "p-chip--caution")]
    [InlineData(Signal.Fail, "p-chip--negative")]
    public async Task Renders_vanilla_chip_class_per_level(Signal level, string css)
    {
        await using var renderer = new HtmlRenderer(new ServiceCollection().BuildServiceProvider(), NullLoggerFactory.Instance);

        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SignalChip>(ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["Name"] = "Build", ["Level"] = level, ["Detail"] = "<b>x</b>" }))).ToHtmlString());

        Assert.Contains($"class=\"{css}\"", html);
        Assert.Contains("title=\"&lt;b&gt;x&lt;/b&gt;\"", html); // untrusted detail is encoded
        Assert.Contains(">Build<", html);
    }
}

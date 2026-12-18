using Anwebte.Core.Scripting;

namespace Anwebte.Scripting.Tests;

public class VisualizerTests
{
    static async Task<(ScriptOutcome O, ScriptContext Ctx)> Run(string source)
    {
        var ctx = new ScriptContext();
        var o = await new JintScriptEngine().RunAsync(new ScriptRun("viz", source), ctx, CancellationToken.None);
        return (o, ctx);
    }

    [Fact]
    public async Task Visualizer_Renders_Template()
    {
        var (o, ctx) = await Run("""
            pm.visualizer.set('<ul>{{#each items}}<li>{{name}} ({{@index}})</li>{{/each}}</ul>{{{raw}}}{{#if missing}}x{{else}}none{{/if}}',
                { items: [{ name: 'a<b' }, { name: 'c' }], raw: '<b>bold</b>' });
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("<ul><li>a&lt;b (0)</li><li>c (1)</li></ul><b>bold</b>none", ctx.VisualizerTemplate);
    }

    [Fact]
    public async Task Visualizer_Clear_And_BadTemplate()
    {
        var (o, ctx) = await Run("pm.visualizer.set('<p>{{x}}</p>', { x: 1 }); pm.visualizer.clear();");
        Assert.True(o.Ok, o.Error);
        Assert.Null(ctx.VisualizerTemplate);
        var (bad, _) = await Run("pm.visualizer.set('{{#each items}}<li>', {});");
        Assert.False(bad.Ok);
        Assert.Contains("each", bad.Error);
    }
}

using System.Diagnostics;
using Anwebte.Core.Scripting;

namespace Anwebte.Scripting.Tests;

public class LibraryTests
{
    static async Task<ScriptOutcome> Run(string source, ScriptContext? ctx = null) =>
        await new JintScriptEngine().RunAsync(new ScriptRun("lib test", source), ctx ?? new ScriptContext(), CancellationToken.None);

    static async Task<string> One(string expression)
    {
        var o = await Run($"console.log({expression});");
        Assert.True(o.Ok, o.Error);
        return o.Console.Single().Text;
    }

    [Theory]
    [InlineData("require('lodash').chunk([1,2,3,4,5], 2).length", "3")]
    [InlineData("_.get({a: {b: [5]}}, 'a.b[0]')", "5")]
    [InlineData("require('moment').utc(0).format('YYYY-MM-DD')", "1970-01-01")]
    [InlineData("require('crypto-js').HmacSHA256('msg', 'key').toString()", "2d93cbc1be167bcb1637a4a23cbff01a7878f0c50ee833954ea5221bb1b8c628")]
    [InlineData("CryptoJS.MD5('abc').toString()", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("CryptoJS.enc.Base64.stringify(CryptoJS.enc.Utf8.parse('hi'))", "aGk=")]
    [InlineData("new (require('ajv'))().validate({type: 'object', required: ['id']}, {id: 1})", "true")]
    [InlineData("tv4.validate({id: 1}, {type: 'object', properties: {id: {type: 'string'}}})", "false")]
    [InlineData("/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(require('uuid').v4())", "true")]
    [InlineData("require('cheerio').load('<ul><li class=a>one</li><li>two</li></ul>')('li.a').text()", "one")]
    [InlineData("cheerio.load('<p id=x title=\"t\">a<b>b</b></p>')('#x').attr('title')", "t")]
    [InlineData("(function(){ const $ = cheerio.load('<ul><li>1</li><li>2</li></ul>'); return $('li').map((i, el) => $(el).text()).get().join(','); })()", "1,2")]
    [InlineData("JSON.stringify(xml2Json('<r><a x=\"1\">t</a><b>2</b></r>'))", "{\"r\":{\"a\":{\"$\":{\"x\":\"1\"},\"_\":\"t\"},\"b\":\"2\"}}")]
    [InlineData("JSON.stringify(require('csv-parse/sync').parse('a,b\\n1,\"x,y\"\\n', {columns: true}))", "[{\"a\":\"1\",\"b\":\"x,y\"}]")]
    [InlineData("Buffer.from('hi').toString('base64') + ' ' + Buffer.from('6869', 'hex').toString() + ' ' + Buffer.from('aGk=', 'base64').toString('utf8')", "aGk= hi hi")]
    [InlineData("require('buffer').Buffer.from('ü').length", "2")]
    [InlineData("btoa('hi') + atob('aGk=')", "aGk=hi")]
    [InlineData("new URL('https://u:p@x.example:8443/a/b?q=1&r=2#h').searchParams.get('r') + ' ' + new URL('https://x.example:8443/a').port", "2 8443")]
    [InlineData("require('url').parse('https://x.example/a?b=c', true).query.b", "c")]
    [InlineData("require('querystring').stringify({a: 1, b: 'x y'})", "a=1&b=x%20y")]
    [InlineData("require('querystring').parse('a=1&b=x%20y').b", "x y")]
    public async Task Require_EveryBundledLibrary(string expression, string expected) => Assert.Equal(expected, await One(expression));

    [Fact]
    public async Task Require_Xml2js_CallbackAndPromise()
    {
        var o = await Run("""
            const xml2js = require('xml2js');
            xml2js.parseString('<root><item id="1">a</item><item id="2">b</item></root>', (err, r) => console.log(err, r.root.item.length, r.root.item[1].$.id, r.root.item[0]._));
            new xml2js.Parser({explicitArray: false}).parseStringPromise('<a><b>1</b></a>').then(r => console.log(r.a.b));
            xml2js.parseString('<broken', (err) => console.log(err ? 'error' : 'no error'));
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal(["null 2 2 a", "error", "1"], o.Console.Select(c => c.Text));
    }

    [Fact]
    public async Task Require_WorkspacePackage()
    {
        var dir = Path.Combine(Path.GetTempPath(), "anwebte-pkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "helpers.js"), "const _ = require('lodash'); module.exports = { sum: (a) => _.sum(a), name: 'helpers' };");
            var ctx = new ScriptContext { PackagesDir = dir };
            var o = await Run("""
                const h = pm.require('helpers');
                console.log(h.sum([1, 2, 3]), h.name, pm.require('@team/helpers') === h);
                try { pm.require('missing'); } catch (e) { console.log(e.message); }
                try { pm.require('npm:left-pad@1.3.0'); } catch (e) { console.log(e.message); }
                try { pm.require('../secrets'); } catch (e) { console.log(e.message); }
                """, ctx);
            Assert.True(o.Ok, o.Error);
            Assert.Equal("6 helpers true", o.Console[0].Text);
            Assert.Contains("missing", o.Console[1].Text);
            Assert.Contains("offline", o.Console[2].Text);
            Assert.Contains("not a package name", o.Console[3].Text);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Require_LoadTimeBudget()
    {
        await Run("require('chai'); require('lodash'); require('moment');");
        // The fastest of three warm runs: other test assemblies share the CPU, the budget is about the engine.
        var best = long.MaxValue;
        for (var i = 0; i < 3 && best >= 300; i++)
        {
            var sw = Stopwatch.StartNew();
            var o = await Run("require('chai'); require('lodash'); require('moment'); pm.expect(1).to.equal(1);");
            Assert.True(o.Ok, o.Error);
            best = Math.Min(best, sw.ElapsedMilliseconds);
        }
        Assert.True(best < 300, $"warm run took {best} ms");
    }
}

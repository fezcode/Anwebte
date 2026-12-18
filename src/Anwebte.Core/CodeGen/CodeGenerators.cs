using System.Text;

namespace Anwebte.Core.CodeGen;

/// <summary>Turns a rendered request into code for one language or tool.</summary>
public interface ICodeGenerator
{
    string Id { get; }
    string Label { get; }
    /// <summary>Editor highlighting hint: javascript, json, xml, text.</summary>
    string Language { get; }
    string Generate(RenderedRequest r);
}

public static class CodeGenerators
{
    public static IReadOnlyList<ICodeGenerator> All { get; } =
    [
        new CurlCode(CurlShell.Bash), new CurlCode(CurlShell.Cmd), new PowerShellCode(), new CSharpCode(), new FetchCode(), new AxiosCode(),
        new NodeHttpsCode(), new PythonCode(), new GoCode(), new JavaOkHttpCode(), new KotlinOkHttpCode(), new PhpCurlCode(), new RubyCode(),
        new RustCode(), new SwiftCode(), new WgetCode(), new HttpieCode(),
    ];

    public static ICodeGenerator? Get(string id) => All.FirstOrDefault(g => g.Id == id);
}

internal static class Esc
{
    /// <summary>A C-family double-quoted literal (C#, Java, Go, JS, Rust, Swift).</summary>
    public static string Dq(string s, bool dollar = false, bool rubyInterp = false, bool braceUnicode = false)
    {
        var sb = new StringBuilder("\"");
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '$' when dollar: sb.Append("\\$"); break;
                case '#' when rubyInterp && i + 1 < s.Length && s[i + 1] is '{' or '@' or '$': sb.Append("\\#"); break;
                default:
                    if (c < 0x20 && braceUnicode) sb.Append($"\\u{{{(int)c:x}}}");
                    else if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// <summary>A single-quoted literal where the quote is doubled (PowerShell) or backslash-escaped (PHP, JS).</summary>
    /// <remarks>PowerShell also ends a single-quoted string at U+2018–U+201B, so those are doubled too.</remarks>
    public static string PsSq(string s)
    {
        var sb = new StringBuilder("'");
        foreach (var c in s)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') sb.Append(c);
            sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }

    /// <summary>A double-quoted Rust or Swift literal: control characters as <c>\u{X}</c>.</summary>
    public static string DqBrace(string s) => Dq(s, braceUnicode: true);

    public static string PhpSq(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    public static string ShSq(string s) => "'" + s.Replace("'", "'\\''") + "'";

    public static IEnumerable<KeyValuePair<string, string>> HeadersExcept(RenderedRequest r, params string[] names) =>
        r.Headers.Where(h => !names.Contains(h.Key, StringComparer.OrdinalIgnoreCase));

    public static string? ContentType(RenderedRequest r) =>
        r.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value;

    public static string FileName(string path) => Path.GetFileName(path.Replace('\\', '/'));

    public static string Lower(string method) => method.ToLowerInvariant();

    public static string Title(string method) => method.Length == 0 ? "Get" : method[0] + method[1..].ToLowerInvariant();
}

sealed class CurlCode(CurlShell shell) : ICodeGenerator
{
    public string Id => shell == CurlShell.Bash ? "curl" : "curl-cmd";
    public string Label => shell == CurlShell.Bash ? "cURL (bash)" : "cURL (Windows cmd)";
    public string Language => "text";
    public string Generate(RenderedRequest r) => CurlGenerator.Generate(r, shell);
}

sealed class PowerShellCode : ICodeGenerator
{
    public string Id => "powershell";
    public string Label => "PowerShell";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder();
        var headers = Esc.HeadersExcept(r, "Content-Type").ToList();
        sb.AppendLine("$headers = @{");
        foreach (var h in headers) sb.AppendLine($"    {Esc.PsSq(h.Key)} = {Esc.PsSq(h.Value)}");
        sb.AppendLine("}");
        var args = new List<string> { $"-Uri {Esc.PsSq(r.Url)}", $"-Method {r.Method}", "-Headers $headers" };
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text:
            case RenderedBodyKind.UrlEncoded:
                sb.AppendLine($"$body = {Esc.PsSq(r.BodyAsText())}");
                args.Add("-Body $body");
                if (Esc.ContentType(r) is { } ct) args.Add($"-ContentType {Esc.PsSq(ct)}");
                break;
            case RenderedBodyKind.Form:
                sb.AppendLine("$form = @{");
                foreach (var p in r.Form) sb.AppendLine($"    {Esc.PsSq(p.Name)} = {(p.IsFile ? $"Get-Item -LiteralPath {Esc.PsSq(p.Value)}" : Esc.PsSq(p.Value))}");
                sb.AppendLine("}");
                args.Add("-Form $form");
                break;
            case RenderedBodyKind.File:
                args.Add($"-InFile {Esc.PsSq(r.FilePath!)}");
                if (Esc.ContentType(r) is { } fct) args.Add($"-ContentType {Esc.PsSq(fct)}");
                break;
        }
        sb.AppendLine($"$response = Invoke-WebRequest {string.Join(" ", args)}");
        sb.Append("$response.Content");
        return sb.ToString();
    }
}

sealed class CSharpCode : ICodeGenerator
{
    public string Id => "csharp";
    public string Label => "C# (HttpClient)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using var client = new HttpClient();");
        sb.AppendLine($"using var request = new HttpRequestMessage(new HttpMethod({Esc.Dq(r.Method)}), {Esc.Dq(r.Url)});");
        foreach (var h in Esc.HeadersExcept(r, "Content-Type"))
            sb.AppendLine($"request.Headers.TryAddWithoutValidation({Esc.Dq(h.Key)}, {Esc.Dq(h.Value)});");
        var ct = Esc.ContentType(r) ?? "text/plain";
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text:
            case RenderedBodyKind.UrlEncoded:
                sb.AppendLine($"request.Content = new StringContent({Esc.Dq(r.BodyAsText())});");
                sb.AppendLine($"request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse({Esc.Dq(ct)});");
                break;
            case RenderedBodyKind.Form:
                sb.AppendLine("var form = new MultipartFormDataContent();");
                foreach (var p in r.Form)
                    sb.AppendLine(p.IsFile
                        ? $"form.Add(new StreamContent(File.OpenRead({Esc.Dq(p.Value)})), {Esc.Dq(p.Name)}, {Esc.Dq(Esc.FileName(p.Value))});"
                        : $"form.Add(new StringContent({Esc.Dq(p.Value)}), {Esc.Dq(p.Name)});");
                sb.AppendLine("request.Content = form;");
                break;
            case RenderedBodyKind.File:
                sb.AppendLine($"request.Content = new StreamContent(File.OpenRead({Esc.Dq(r.FilePath!)}));");
                break;
        }
        sb.AppendLine("using var response = await client.SendAsync(request);");
        sb.Append("Console.WriteLine(await response.Content.ReadAsStringAsync());");
        return sb.ToString();
    }
}

sealed class FetchCode : ICodeGenerator
{
    public string Id => "fetch";
    public string Label => "JavaScript (fetch)";
    public string Language => "javascript";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder();
        var isForm = r.BodyKind == RenderedBodyKind.Form;
        if (isForm || r.BodyKind == RenderedBodyKind.File) sb.AppendLine("import fs from \"node:fs\";").AppendLine();
        if (isForm)
        {
            sb.AppendLine("const form = new FormData();");
            foreach (var p in r.Form)
                sb.AppendLine(p.IsFile
                    ? $"form.append({Esc.Dq(p.Name)}, await fs.openAsBlob({Esc.Dq(p.Value)}), {Esc.Dq(Esc.FileName(p.Value))});"
                    : $"form.append({Esc.Dq(p.Name)}, {Esc.Dq(p.Value)});");
            sb.AppendLine();
        }
        sb.AppendLine($"const response = await fetch({Esc.Dq(r.Url)}, {{");
        sb.AppendLine($"  method: {Esc.Dq(r.Method)},");
        var headers = isForm ? Esc.HeadersExcept(r, "Content-Type") : r.Headers;
        sb.AppendLine("  headers: {");
        foreach (var h in headers) sb.AppendLine($"    {Esc.Dq(h.Key)}: {Esc.Dq(h.Value)},");
        sb.AppendLine("  },");
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: sb.AppendLine($"  body: {Esc.Dq(r.BodyAsText())},"); break;
            case RenderedBodyKind.Form: sb.AppendLine("  body: form,"); break;
            case RenderedBodyKind.File: sb.AppendLine($"  body: fs.readFileSync({Esc.Dq(r.FilePath!)}),"); break;
        }
        sb.AppendLine("});");
        sb.Append("console.log(await response.text());");
        return sb.ToString();
    }
}

sealed class AxiosCode : ICodeGenerator
{
    public string Id => "axios";
    public string Label => "JavaScript (axios)";
    public string Language => "javascript";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder("import axios from \"axios\";\n");
        if (r.BodyKind is RenderedBodyKind.Form or RenderedBodyKind.File) sb.AppendLine("import fs from \"node:fs\";");
        sb.AppendLine();
        if (r.BodyKind == RenderedBodyKind.Form)
        {
            sb.AppendLine("const form = new FormData();");
            foreach (var p in r.Form)
                sb.AppendLine(p.IsFile
                    ? $"form.append({Esc.Dq(p.Name)}, await fs.openAsBlob({Esc.Dq(p.Value)}), {Esc.Dq(Esc.FileName(p.Value))});"
                    : $"form.append({Esc.Dq(p.Name)}, {Esc.Dq(p.Value)});");
            sb.AppendLine();
        }
        sb.AppendLine("const response = await axios({");
        sb.AppendLine($"  method: {Esc.Dq(Esc.Lower(r.Method))},");
        sb.AppendLine($"  url: {Esc.Dq(r.Url)},");
        sb.AppendLine("  headers: {");
        foreach (var h in r.BodyKind == RenderedBodyKind.Form ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"    {Esc.Dq(h.Key)}: {Esc.Dq(h.Value)},");
        sb.AppendLine("  },");
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: sb.AppendLine($"  data: {Esc.Dq(r.BodyAsText())},"); break;
            case RenderedBodyKind.Form: sb.AppendLine("  data: form,"); break;
            case RenderedBodyKind.File: sb.AppendLine($"  data: fs.readFileSync({Esc.Dq(r.FilePath!)}),"); break;
        }
        sb.AppendLine("  transformResponse: (data) => data,");
        sb.AppendLine("});");
        sb.Append("console.log(response.data);");
        return sb.ToString();
    }
}

sealed class NodeHttpsCode : ICodeGenerator
{
    public string Id => "node";
    public string Label => "Node.js (https)";
    public string Language => "javascript";

    public string Generate(RenderedRequest r)
    {
        var secure = r.Url.StartsWith("https", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder($"import {(secure ? "https" : "http")} from \"node:{(secure ? "https" : "http")}\";\n");
        if (r.BodyKind == RenderedBodyKind.File) sb.AppendLine("import fs from \"node:fs\";");
        sb.AppendLine();
        sb.AppendLine($"const request = {(secure ? "https" : "http")}.request({Esc.Dq(r.Url)}, {{");
        sb.AppendLine($"  method: {Esc.Dq(r.Method)},");
        sb.AppendLine("  headers: {");
        foreach (var h in r.Headers) sb.AppendLine($"    {Esc.Dq(h.Key)}: {Esc.Dq(h.Value)},");
        sb.AppendLine("  },");
        sb.AppendLine("}, (response) => {");
        sb.AppendLine("  let body = \"\";");
        sb.AppendLine("  response.on(\"data\", (chunk) => (body += chunk));");
        sb.AppendLine("  response.on(\"end\", () => console.log(response.statusCode, body));");
        sb.AppendLine("});");
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: sb.AppendLine($"request.write({Esc.Dq(r.BodyAsText())});"); break;
            case RenderedBodyKind.File: sb.AppendLine($"request.write(fs.readFileSync({Esc.Dq(r.FilePath!)}));"); break;
            case RenderedBodyKind.Form: sb.AppendLine("// Multipart bodies: use fetch with FormData (see the fetch snippet)."); break;
        }
        sb.Append("request.end();");
        return sb.ToString();
    }
}

sealed class PythonCode : ICodeGenerator
{
    public string Id => "python";
    public string Label => "Python (requests)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder("import requests\n\n");
        sb.AppendLine($"url = {Esc.Dq(r.Url)}");
        var isForm = r.BodyKind == RenderedBodyKind.Form;
        sb.AppendLine("headers = {");
        foreach (var h in isForm ? Esc.HeadersExcept(r, "Content-Type") : r.Headers) sb.AppendLine($"    {Esc.Dq(h.Key)}: {Esc.Dq(h.Value)},");
        sb.AppendLine("}");
        var extra = "";
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text:
                sb.AppendLine($"payload = {Esc.Dq(r.BodyText)}");
                extra = ", data=payload.encode(\"utf-8\")";
                break;
            case RenderedBodyKind.UrlEncoded:
                sb.AppendLine("payload = {");
                foreach (var p in r.UrlEncoded) sb.AppendLine($"    {Esc.Dq(p.Key)}: {Esc.Dq(p.Value)},");
                sb.AppendLine("}");
                extra = ", data=payload";
                break;
            case RenderedBodyKind.Form:
                sb.AppendLine("data = {");
                foreach (var p in r.Form.Where(p => !p.IsFile)) sb.AppendLine($"    {Esc.Dq(p.Name)}: {Esc.Dq(p.Value)},");
                sb.AppendLine("}");
                sb.AppendLine("files = {");
                foreach (var p in r.Form.Where(p => p.IsFile)) sb.AppendLine($"    {Esc.Dq(p.Name)}: open({Esc.Dq(p.Value)}, \"rb\"),");
                sb.AppendLine("}");
                extra = ", data=data, files=files";
                break;
            case RenderedBodyKind.File:
                extra = $", data=open({Esc.Dq(r.FilePath!)}, \"rb\")";
                break;
        }
        sb.AppendLine();
        sb.AppendLine($"response = requests.request({Esc.Dq(r.Method)}, url, headers=headers{extra})");
        sb.Append("print(response.status_code, response.text)");
        return sb.ToString();
    }
}

sealed class GoCode : ICodeGenerator
{
    public string Id => "go";
    public string Label => "Go (net/http)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var imports = new SortedSet<string> { "fmt", "io", "net/http" };
        var body = new StringBuilder();
        var reader = "nil";
        var isForm = r.BodyKind == RenderedBodyKind.Form;
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded:
                imports.Add("strings");
                reader = $"strings.NewReader({Esc.Dq(r.BodyAsText())})";
                break;
            case RenderedBodyKind.File:
                imports.Add("os");
                body.AppendLine($"\tfile, err := os.Open({Esc.Dq(r.FilePath!)})");
                body.AppendLine("\tif err != nil {\n\t\tpanic(err)\n\t}\n\tdefer file.Close()");
                reader = "file";
                break;
            case RenderedBodyKind.Form:
                imports.UnionWith(["bytes", "mime/multipart", "os"]);
                body.AppendLine("\tpayload := &bytes.Buffer{}");
                body.AppendLine("\twriter := multipart.NewWriter(payload)");
                foreach (var p in r.Form)
                {
                    if (p.IsFile)
                    {
                        body.AppendLine($"\tif f, err := os.Open({Esc.Dq(p.Value)}); err == nil {{");
                        body.AppendLine($"\t\tpart, _ := writer.CreateFormFile({Esc.Dq(p.Name)}, {Esc.Dq(Esc.FileName(p.Value))})");
                        body.AppendLine("\t\tio.Copy(part, f)\n\t\tf.Close()\n\t}");
                    }
                    else body.AppendLine($"\twriter.WriteField({Esc.Dq(p.Name)}, {Esc.Dq(p.Value)})");
                }
                body.AppendLine("\twriter.Close()");
                reader = "payload";
                break;
        }
        var sb = new StringBuilder("package main\n\nimport (\n");
        foreach (var i in imports) sb.AppendLine($"\t\"{i}\"");
        sb.AppendLine(")\n\nfunc main() {");
        sb.Append(body);
        sb.AppendLine($"\treq, err := http.NewRequest({Esc.Dq(r.Method)}, {Esc.Dq(r.Url)}, {reader})");
        sb.AppendLine("\tif err != nil {\n\t\tpanic(err)\n\t}");
        foreach (var h in isForm ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"\treq.Header.Add({Esc.Dq(h.Key)}, {Esc.Dq(h.Value)})");
        if (isForm) sb.AppendLine("\treq.Header.Set(\"Content-Type\", writer.FormDataContentType())");
        sb.AppendLine("\tres, err := http.DefaultClient.Do(req)");
        sb.AppendLine("\tif err != nil {\n\t\tpanic(err)\n\t}\n\tdefer res.Body.Close()");
        sb.AppendLine("\tdata, _ := io.ReadAll(res.Body)");
        sb.AppendLine("\tfmt.Println(res.Status, string(data))");
        sb.Append('}');
        return sb.ToString();
    }
}

sealed class JavaOkHttpCode : ICodeGenerator
{
    public string Id => "java";
    public string Label => "Java (OkHttp)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder("OkHttpClient client = new OkHttpClient();\n");
        var body = "null";
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded:
                sb.AppendLine($"MediaType mediaType = MediaType.parse({Esc.Dq(Esc.ContentType(r) ?? "text/plain")});");
                sb.AppendLine($"RequestBody body = RequestBody.create({Esc.Dq(r.BodyAsText())}, mediaType);");
                body = "body";
                break;
            case RenderedBodyKind.Form:
                sb.AppendLine("RequestBody body = new MultipartBody.Builder().setType(MultipartBody.FORM)");
                foreach (var p in r.Form)
                    sb.AppendLine(p.IsFile
                        ? $"    .addFormDataPart({Esc.Dq(p.Name)}, {Esc.Dq(Esc.FileName(p.Value))}, RequestBody.create(new java.io.File({Esc.Dq(p.Value)}), MediaType.parse(\"application/octet-stream\")))"
                        : $"    .addFormDataPart({Esc.Dq(p.Name)}, {Esc.Dq(p.Value)})");
                sb.AppendLine("    .build();");
                body = "body";
                break;
            case RenderedBodyKind.File:
                sb.AppendLine($"RequestBody body = RequestBody.create(new java.io.File({Esc.Dq(r.FilePath!)}), MediaType.parse(\"application/octet-stream\"));");
                body = "body";
                break;
        }
        sb.AppendLine("Request request = new Request.Builder()");
        sb.AppendLine($"    .url({Esc.Dq(r.Url)})");
        sb.AppendLine($"    .method({Esc.Dq(r.Method)}, {body})");
        foreach (var h in r.BodyKind == RenderedBodyKind.Form ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"    .addHeader({Esc.Dq(h.Key)}, {Esc.Dq(h.Value)})");
        sb.AppendLine("    .build();");
        sb.AppendLine("Response response = client.newCall(request).execute();");
        sb.Append("System.out.println(response.body().string());");
        return sb.ToString();
    }
}

sealed class KotlinOkHttpCode : ICodeGenerator
{
    public string Id => "kotlin";
    public string Label => "Kotlin (OkHttp)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        static string K(string s) => Esc.Dq(s, dollar: true);
        var sb = new StringBuilder("val client = OkHttpClient()\n");
        var body = "null";
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded:
                sb.AppendLine($"val body = {K(r.BodyAsText())}.toRequestBody({K(Esc.ContentType(r) ?? "text/plain")}.toMediaType())");
                body = "body";
                break;
            case RenderedBodyKind.Form:
                sb.AppendLine("val body = MultipartBody.Builder().setType(MultipartBody.FORM)");
                foreach (var p in r.Form)
                    sb.AppendLine(p.IsFile
                        ? $"    .addFormDataPart({K(p.Name)}, {K(Esc.FileName(p.Value))}, java.io.File({K(p.Value)}).asRequestBody(\"application/octet-stream\".toMediaType()))"
                        : $"    .addFormDataPart({K(p.Name)}, {K(p.Value)})");
                sb.AppendLine("    .build()");
                body = "body";
                break;
            case RenderedBodyKind.File:
                sb.AppendLine($"val body = java.io.File({K(r.FilePath!)}).asRequestBody(\"application/octet-stream\".toMediaType())");
                body = "body";
                break;
        }
        sb.AppendLine("val request = Request.Builder()");
        sb.AppendLine($"    .url({K(r.Url)})");
        sb.AppendLine($"    .method({K(r.Method)}, {body})");
        foreach (var h in r.BodyKind == RenderedBodyKind.Form ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"    .addHeader({K(h.Key)}, {K(h.Value)})");
        sb.AppendLine("    .build()");
        sb.Append("client.newCall(request).execute().use { response -> println(response.body?.string()) }");
        return sb.ToString();
    }
}

sealed class PhpCurlCode : ICodeGenerator
{
    public string Id => "php";
    public string Label => "PHP (cURL)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder("<?php\n\n$curl = curl_init();\n\ncurl_setopt_array($curl, [\n");
        sb.AppendLine($"    CURLOPT_URL => {Esc.PhpSq(r.Url)},");
        sb.AppendLine("    CURLOPT_RETURNTRANSFER => true,");
        sb.AppendLine("    CURLOPT_FOLLOWLOCATION => true,");
        sb.AppendLine($"    CURLOPT_CUSTOMREQUEST => {Esc.PhpSq(r.Method)},");
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: sb.AppendLine($"    CURLOPT_POSTFIELDS => {Esc.PhpSq(r.BodyAsText())},"); break;
            case RenderedBodyKind.Form:
                sb.AppendLine("    CURLOPT_POSTFIELDS => [");
                foreach (var p in r.Form)
                    sb.AppendLine($"        {Esc.PhpSq(p.Name)} => {(p.IsFile ? $"new CURLFile({Esc.PhpSq(p.Value)})" : Esc.PhpSq(p.Value))},");
                sb.AppendLine("    ],");
                break;
            case RenderedBodyKind.File: sb.AppendLine($"    CURLOPT_POSTFIELDS => file_get_contents({Esc.PhpSq(r.FilePath!)}),"); break;
        }
        sb.AppendLine("    CURLOPT_HTTPHEADER => [");
        foreach (var h in r.BodyKind == RenderedBodyKind.Form ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"        {Esc.PhpSq(h.Key + ": " + h.Value)},");
        sb.AppendLine("    ],");
        sb.AppendLine("]);\n\n$response = curl_exec($curl);\ncurl_close($curl);\necho $response;");
        return sb.ToString().TrimEnd();
    }
}

sealed class RubyCode : ICodeGenerator
{
    public string Id => "ruby";
    public string Label => "Ruby (Net::HTTP)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        static string R(string s) => Esc.Dq(s, rubyInterp: true);
        var sb = new StringBuilder("require \"uri\"\nrequire \"net/http\"\n\n");
        sb.AppendLine($"url = URI({R(r.Url)})");
        sb.AppendLine("http = Net::HTTP.new(url.host, url.port)");
        sb.AppendLine("http.use_ssl = url.scheme == \"https\"");
        sb.AppendLine($"request = Net::HTTPGenericRequest.new({R(r.Method)}, {(r.BodyKind == RenderedBodyKind.None ? "false" : "true")}, true, url)");
        foreach (var h in r.BodyKind == RenderedBodyKind.Form ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"request[{R(h.Key)}] = {R(h.Value)}");
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: sb.AppendLine($"request.body = {R(r.BodyAsText())}"); break;
            case RenderedBodyKind.Form:
                var parts = r.Form.Select(p => p.IsFile ? $"[{R(p.Name)}, File.open({R(p.Value)})]" : $"[{R(p.Name)}, {R(p.Value)}]");
                sb.AppendLine($"request.set_form([{string.Join(", ", parts)}], \"multipart/form-data\")");
                break;
            case RenderedBodyKind.File: sb.AppendLine($"request.body = File.binread({R(r.FilePath!)})"); break;
        }
        sb.AppendLine("response = http.request(request)");
        sb.Append("puts response.code, response.read_body");
        return sb.ToString();
    }
}

sealed class RustCode : ICodeGenerator
{
    public string Id => "rust";
    public string Label => "Rust (reqwest)";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder("fn main() -> Result<(), Box<dyn std::error::Error>> {\n");
        sb.AppendLine("    let client = reqwest::blocking::Client::new();");
        if (r.BodyKind == RenderedBodyKind.Form)
        {
            sb.AppendLine("    let form = reqwest::blocking::multipart::Form::new()");
            foreach (var p in r.Form)
                sb.AppendLine(p.IsFile ? $"        .file({Esc.DqBrace(p.Name)}, {Esc.DqBrace(p.Value)})?" : $"        .text({Esc.DqBrace(p.Name)}, {Esc.DqBrace(p.Value)})");
            sb.AppendLine("        ;");
        }
        sb.AppendLine($"    let response = client.request(reqwest::Method::from_bytes(b{Esc.DqBrace(r.Method)})?, {Esc.DqBrace(r.Url)})");
        foreach (var h in r.BodyKind == RenderedBodyKind.Form ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"        .header({Esc.DqBrace(h.Key)}, {Esc.DqBrace(h.Value)})");
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: sb.AppendLine($"        .body({Esc.DqBrace(r.BodyAsText())})"); break;
            case RenderedBodyKind.Form: sb.AppendLine("        .multipart(form)"); break;
            case RenderedBodyKind.File: sb.AppendLine($"        .body(std::fs::read({Esc.DqBrace(r.FilePath!)})?)"); break;
        }
        sb.AppendLine("        .send()?;");
        sb.AppendLine("    println!(\"{} {}\", response.status(), response.text()?);");
        sb.AppendLine("    Ok(())");
        sb.Append('}');
        return sb.ToString();
    }
}

sealed class SwiftCode : ICodeGenerator
{
    public string Id => "swift";
    public string Label => "Swift (URLSession)";
    public string Language => "text";

    /// <summary>A name inside a Content-Disposition header inside a Swift literal: no quotes, Swift escapes for the rest.</summary>
    static string SwiftName(string s) => Esc.DqBrace(s.Replace("\"", ""))[1..^1];

    public string Generate(RenderedRequest r)
    {
        var sb = new StringBuilder("import Foundation\n\n");
        sb.AppendLine($"var request = URLRequest(url: URL(string: {Esc.DqBrace(r.Url)})!)");
        sb.AppendLine($"request.httpMethod = {Esc.DqBrace(r.Method)}");
        foreach (var h in r.BodyKind == RenderedBodyKind.Form ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            sb.AppendLine($"request.addValue({Esc.DqBrace(h.Value)}, forHTTPHeaderField: {Esc.DqBrace(h.Key)})");
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: sb.AppendLine($"request.httpBody = {Esc.DqBrace(r.BodyAsText())}.data(using: .utf8)"); break;
            case RenderedBodyKind.File: sb.AppendLine($"request.httpBody = try Data(contentsOf: URL(fileURLWithPath: {Esc.DqBrace(r.FilePath!)}))"); break;
            case RenderedBodyKind.Form:
                sb.AppendLine("let boundary = UUID().uuidString");
                sb.AppendLine("request.addValue(\"multipart/form-data; boundary=\\(boundary)\", forHTTPHeaderField: \"Content-Type\")");
                sb.AppendLine("var body = Data()");
                foreach (var p in r.Form)
                {
                    sb.AppendLine("body.append(\"--\\(boundary)\\r\\n\".data(using: .utf8)!)");
                    if (p.IsFile)
                    {
                        sb.AppendLine($"body.append(\"Content-Disposition: form-data; name=\\\"{SwiftName(p.Name)}\\\"; filename=\\\"{SwiftName(Esc.FileName(p.Value))}\\\"\\r\\n\\r\\n\".data(using: .utf8)!)");
                        sb.AppendLine($"body.append(try Data(contentsOf: URL(fileURLWithPath: {Esc.DqBrace(p.Value)})))");
                        sb.AppendLine("body.append(\"\\r\\n\".data(using: .utf8)!)");
                    }
                    else
                    {
                        sb.AppendLine($"body.append(\"Content-Disposition: form-data; name=\\\"{SwiftName(p.Name)}\\\"\\r\\n\\r\\n\".data(using: .utf8)!)");
                        sb.AppendLine($"body.append({Esc.DqBrace(p.Value)}.data(using: .utf8)!)");
                        sb.AppendLine("body.append(\"\\r\\n\".data(using: .utf8)!)");
                    }
                }
                sb.AppendLine("body.append(\"--\\(boundary)--\\r\\n\".data(using: .utf8)!)");
                sb.AppendLine("request.httpBody = body");
                break;
        }
        sb.AppendLine();
        sb.AppendLine("let (data, response) = try await URLSession.shared.data(for: request)");
        sb.Append("print((response as? HTTPURLResponse)?.statusCode ?? 0, String(decoding: data, as: UTF8.self))");
        return sb.ToString();
    }
}

sealed class WgetCode : ICodeGenerator
{
    public string Id => "wget";
    public string Label => "wget";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var args = new List<string> { $"--method={r.Method}" };
        foreach (var h in r.Headers) args.Add("--header=" + Esc.ShSq($"{h.Key}: {h.Value}"));
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text or RenderedBodyKind.UrlEncoded: args.Add("--body-data=" + Esc.ShSq(r.BodyAsText())); break;
            case RenderedBodyKind.File: args.Add("--body-file=" + Esc.ShSq(r.FilePath!)); break;
            case RenderedBodyKind.Form: args.Add("# wget cannot build multipart bodies; use curl -F"); break;
        }
        args.Add("--output-document=-");
        args.Add(Esc.ShSq(r.Url));
        return "wget \\\n  " + string.Join(" \\\n  ", args.Where(a => !a.StartsWith('#'))) +
               (r.BodyKind == RenderedBodyKind.Form ? "\n# wget cannot build multipart bodies; use the cURL snippet for form-data." : "");
    }
}

sealed class HttpieCode : ICodeGenerator
{
    public string Id => "httpie";
    public string Label => "HTTPie";
    public string Language => "text";

    public string Generate(RenderedRequest r)
    {
        var parts = new List<string>();
        var stdin = "";
        switch (r.BodyKind)
        {
            case RenderedBodyKind.UrlEncoded:
                parts.Add("http --form");
                break;
            case RenderedBodyKind.Form:
                parts.Add("http --multipart");
                break;
            default:
                parts.Add("http");
                break;
        }
        parts.Add(r.Method);
        parts.Add(Esc.ShSq(r.Url));
        foreach (var h in r.BodyKind is RenderedBodyKind.Form or RenderedBodyKind.UrlEncoded ? Esc.HeadersExcept(r, "Content-Type") : r.Headers)
            parts.Add(Esc.ShSq($"{h.Key}:{h.Value}"));
        switch (r.BodyKind)
        {
            case RenderedBodyKind.UrlEncoded:
                foreach (var p in r.UrlEncoded) parts.Add(Esc.ShSq($"{p.Key}={(p.Value.StartsWith('@') ? "\\" : "")}{p.Value}"));
                break;
            case RenderedBodyKind.Form:
                // A text value starting with @ would make HTTPie embed a file (name=@path); the backslash keeps it literal.
                foreach (var p in r.Form) parts.Add(Esc.ShSq(p.IsFile ? $"{p.Name}@{p.Value}" : $"{p.Name}={(p.Value.StartsWith('@') ? "\\" : "")}{p.Value}"));
                break;
            case RenderedBodyKind.Text:
                stdin = " <<< " + Esc.ShSq(r.BodyText);
                break;
            case RenderedBodyKind.File:
                stdin = " < " + Esc.ShSq(r.FilePath!);
                break;
        }
        return string.Join(" ", parts) + stdin;
    }
}

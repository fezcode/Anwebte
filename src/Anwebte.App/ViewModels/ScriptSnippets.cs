namespace Anwebte.App.ViewModels;

/// <summary>A ready-made piece of script (Postman's common snippets). ForPre/ForTest say which editor offers it.</summary>
public sealed record ScriptSnippet(string Name, string Code, bool ForPre, bool ForTest);

public static class ScriptSnippetList
{
    public static readonly IReadOnlyList<ScriptSnippet> All =
    [
        new("Status code is 200", "pm.test(\"Status code is 200\", function () {\n  pm.response.to.have.status(200);\n});", false, true),
        new("Response time is less than 200ms", "pm.test(\"Response time is less than 200ms\", function () {\n  pm.expect(pm.response.responseTime).to.be.below(200);\n});", false, true),
        new("Response body: JSON value check", "pm.test(\"Your test name\", function () {\n  var jsonData = pm.response.json();\n  pm.expect(jsonData.value).to.eql(100);\n});", false, true),
        new("Response body: Contains string", "pm.test(\"Body matches string\", function () {\n  pm.expect(pm.response.text()).to.include(\"string_you_want_to_search\");\n});", false, true),
        new("Response headers: Content-Type header check", "pm.test(\"Content-Type is present\", function () {\n  pm.response.to.have.header(\"Content-Type\");\n});", false, true),
        new("Successful POST request", "pm.test(\"Successful POST request\", function () {\n  pm.expect(pm.response.code).to.be.oneOf([201, 202]);\n});", false, true),
        new("Response matches JSON schema", "const schema = {\n  type: \"object\",\n  required: [\"id\"],\n  properties: { id: { type: \"integer\" } }\n};\npm.test(\"Schema is valid\", function () {\n  pm.response.to.have.jsonSchema(schema);\n});", false, true),
        new("Save a response value to a variable", "pm.environment.set(\"token\", pm.response.json().token);", false, true),
        new("Set an environment variable", "pm.environment.set(\"variable_key\", \"variable_value\");", true, true),
        new("Get an environment variable", "pm.environment.get(\"variable_key\");", true, true),
        new("Set a collection variable", "pm.collectionVariables.set(\"variable_key\", \"variable_value\");", true, true),
        new("Set a global variable", "pm.globals.set(\"variable_key\", \"variable_value\");", true, true),
        new("Get a variable", "pm.variables.get(\"variable_key\");", true, true),
        new("Clear an environment variable", "pm.environment.unset(\"variable_key\");", true, true),
        new("Set a timestamp variable", "pm.environment.set(\"timestamp\", String(Math.floor(Date.now() / 1000)));", true, false),
        new("Add a header", "pm.request.headers.upsert({ key: \"X-Request-Id\", value: require(\"uuid\").v4() });", true, false),
        new("Sign the request (HMAC)", "const ts = String(Math.floor(Date.now() / 1000));\nconst sig = CryptoJS.HmacSHA256(pm.request.method + ts, pm.environment.get(\"secret\")).toString();\npm.request.headers.upsert({ key: \"X-Timestamp\", value: ts });\npm.request.headers.upsert({ key: \"X-Signature\", value: sig });", true, false),
        new("Send a request", "const res = await pm.sendRequest(\"https://postman-echo.com/get\");\nconsole.log(res.json());", true, true),
    ];
}

using System.Text.Json;
using XrmAgent.Core.Models;

// Configuration contains a reference; the secret itself is resolved by Infrastructure at runtime.
var settings = new EnvironmentSettings
{
    EnvironmentId = "example-environment",
    ModelCredentialReference = "env:XRM_AGENT_SECRET_MODEL"
};
Console.WriteLine(JsonSerializer.Serialize(settings, XrmJson.Options));

# Migrating legacy configuration

`EnvConfig` and the AES-CBC helpers are legacy compatibility code. CBC ciphertext is unauthenticated and must not be trusted or created for new configuration. `EnvConfig.SaveToFile` is disabled; serializing legacy models excludes the key and decrypted credential properties. `EnvConfig.LoadFromFile` can still read the old format for an explicit, controlled migration. The corrected key decoder accepts a Base64-encoded 32-byte key.

1. Protect and back up an existing legacy file without publishing or logging it. Treat any file that contained a key and encrypted or plaintext credentials as sensitive. Rotate credentials if they were exposed. This project does not automatically discover, copy, delete or rotate existing files or credentials.
2. In a trusted local process, read the legacy file with `EnvConfig.LoadFromFile`, obtain the decrypted values only for migration, and move each secret into the deployment's approved secret store. Do not serialize the returned `AIConfig` or `CRMConfig` as a way to transfer credentials.
3. Save only `EnvironmentSettings` and non-secret references, using `XrmJson.Options` for the camelCase JSON shown below. The available resolver supports `env:XRM_AGENT_SECRET_` followed by uppercase letters, digits or underscores. Set the referenced process environment variable through your deployment's secret mechanism; environment variables are a basic local option, not a substitute for a managed vault and its access controls in production.
4. Configure and verify the intended identity provider and environment mapping before using the new settings. Remove a legacy copy only under your organization's retention policy after the migration is verified.

Example settings with no secret value:

```json
{
  "environmentId": "example-environment",
  "modelEndpoint": "https://model.example.invalid/v1",
  "modelCredentialReference": "env:XRM_AGENT_SECRET_MODEL",
  "dataverseEndpoint": "https://example.crm.dynamics.com",
  "dataverseCredentialReference": "env:XRM_AGENT_SECRET_DATAVERSE"
}
```

Endpoints reject user info, query strings and fragments so those fields cannot accidentally carry URL credentials. This DTO and resolver are available for future provider/gateway construction; those integrations are not implemented yet.

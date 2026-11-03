using System;
using System.Collections.Generic;
using System.Text;

namespace PowerAgentBox.Models
{
    public class EnvConfig
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string? SecretKey { get; set; }
        public string? EncryptedAIConfig { get; set; }
        public string? EncryptedCRMConfig { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public AIConfig? AIConfig
        {
            get
            {
                if (string.IsNullOrEmpty(EncryptedAIConfig) || string.IsNullOrEmpty(SecretKey))
                    return null;
#pragma warning disable CS0618 // Explicitly retained only for migration from legacy files.
                var decryptedJson = Utils.Decrypt(EncryptedAIConfig, SecretKey);
#pragma warning restore CS0618
                var legacy = System.Text.Json.JsonSerializer.Deserialize<LegacyAIConfig>(decryptedJson);
                return legacy is null ? null : new AIConfig { ApiKey = legacy.ApiKey ?? "", EndPoint = legacy.EndPoint ?? "", Model = legacy.Model ?? "" };
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public CRMConfig? CRMConfig
        {
            get
            {
                if (string.IsNullOrEmpty(EncryptedCRMConfig) || string.IsNullOrEmpty(SecretKey))
                    return null;
#pragma warning disable CS0618 // Explicitly retained only for migration from legacy files.
                var decryptedJson = Utils.Decrypt(EncryptedCRMConfig, SecretKey);
#pragma warning restore CS0618
                var legacy = System.Text.Json.JsonSerializer.Deserialize<LegacyCRMConfig>(decryptedJson);
                return legacy is null ? null : new CRMConfig { DataverseUrl = legacy.DataverseUrl ?? "", ClientId = legacy.ClientId ?? "", ClientSecret = legacy.ClientSecret ?? "" };
            }
        }

        public static EnvConfig? LoadFromFile(string filePath)
        {
            if (!System.IO.File.Exists(filePath))
                throw new System.IO.FileNotFoundException($"Configuration file not found: {filePath}");
            var json = System.IO.File.ReadAllText(filePath);
            var legacy = System.Text.Json.JsonSerializer.Deserialize<LegacyFile>(json);
            return legacy is null ? null : new EnvConfig
            {
                SecretKey = legacy.SecretKey,
                EncryptedAIConfig = legacy.EncryptedAIConfig,
                EncryptedCRMConfig = legacy.EncryptedCRMConfig
            };
        }

        public void SaveToFile(string filePath)
        {
            throw new NotSupportedException("Legacy configuration persistence is retired; save non-secret environment settings and external secret references instead.");
        }

        private sealed class LegacyFile
        {
            public string? SecretKey { get; set; }
            public string? EncryptedAIConfig { get; set; }
            public string? EncryptedCRMConfig { get; set; }
        }

        private sealed class LegacyAIConfig
        {
            public string? ApiKey { get; set; }
            public string? EndPoint { get; set; }
            public string? Model { get; set; }
        }

        private sealed class LegacyCRMConfig
        {
            public string? DataverseUrl { get; set; }
            public string? ClientId { get; set; }
            public string? ClientSecret { get; set; }
        }
    }
}

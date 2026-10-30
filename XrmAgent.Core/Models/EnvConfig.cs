using System;
using System.Collections.Generic;
using System.Text;

namespace PowerAgentBox.Models
{
    public class EnvConfig
    {
        public string? SecretKey { get; set; }
        public string? EncryptedAIConfig { get; set; }
        public string? EncryptedCRMConfig { get; set; }

        public AIConfig? AIConfig
        {
            get
            {
                if (string.IsNullOrEmpty(EncryptedAIConfig) || string.IsNullOrEmpty(SecretKey))
                    return null;
                var decryptedJson = Utils.Decrypt(EncryptedAIConfig, SecretKey);
                return System.Text.Json.JsonSerializer.Deserialize<AIConfig>(decryptedJson);
            }
        }

        public CRMConfig? CRMConfig
        {
            get
            {
                if (string.IsNullOrEmpty(EncryptedCRMConfig) || string.IsNullOrEmpty(SecretKey))
                    return null;
                var decryptedJson = Utils.Decrypt(EncryptedCRMConfig, SecretKey);
                return System.Text.Json.JsonSerializer.Deserialize<CRMConfig>(decryptedJson);
            }
        }

        public static EnvConfig? LoadFromFile(string filePath)
        {
            if (!System.IO.File.Exists(filePath))
                throw new System.IO.FileNotFoundException($"Configuration file not found: {filePath}");
            var json = System.IO.File.ReadAllText(filePath);
            return System.Text.Json.JsonSerializer.Deserialize<EnvConfig>(json);
        }

        public void SaveToFile(string filePath)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(this, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            System.IO.File.WriteAllText(filePath, json);
        }
    }
}

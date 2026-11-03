namespace PowerAgentBox.Models
{
    public class AIConfig
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string ApiKey { get; set; } = string.Empty;
        public string EndPoint { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
    }
}

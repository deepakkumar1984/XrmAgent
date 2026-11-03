using System;
using System.Collections.Generic;
using System.Text;

namespace PowerAgentBox.Models
{
    public class CRMConfig
    {
        public string DataverseUrl { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonIgnore]
        public string ClientSecret { get; set; } = string.Empty;
    }
}

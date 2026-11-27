using Azure;
using Azure.AI.OpenAI;
using Microsoft.Extensions.Configuration;
using Phuoc_AI.Core.Configuration;

namespace Phuoc_AI.Core.AIClient
{
    public class AIClient
    {
        private readonly AzureOpenAIClient _client;

        public AIClient(IConfiguration config)
        {
            var endpoint = new Uri(config.Required("AzureOpenAI:Endpoint"));
            var key = config.Required("AzureOpenAI:ApiKey");

            _client = new AzureOpenAIClient(
                endpoint,
                new AzureKeyCredential(key));
        }

        public AzureOpenAIClient GetClient()
        {
            return _client;
        }
    }
}

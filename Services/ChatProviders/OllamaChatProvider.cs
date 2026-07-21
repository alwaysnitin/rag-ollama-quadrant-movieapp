using Microsoft.SemanticKernel;
using RAGMovieAppSK.Configuration;

namespace RAGMovieAppSK.Services.ChatProviders;

/// <summary>Wires Ollama (local) as the chat completion provider. Selected when Rag:ChatProvider = "Ollama".</summary>
public class OllamaChatProvider : IChatProviderConfigurator
{
    public string ProviderName => "Ollama";

    public void Configure(IKernelBuilder kernelBuilder, RagOptions options)
    {
        // Dedicated HttpClient with an extended timeout - local models can be slow to respond,
        // especially larger ones or on CPU-only/modest hardware.
        var httpClient = new HttpClient
        {
            BaseAddress = new Uri(options.OllamaEndpoint),
            Timeout = TimeSpan.FromMinutes(options.HttpTimeoutMinutes)
        };

        kernelBuilder.Services.AddOllamaChatCompletion(
            modelId: options.ChatModelId,
            httpClient: httpClient
        );
    }
}

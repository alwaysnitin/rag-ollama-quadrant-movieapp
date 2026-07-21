using Microsoft.SemanticKernel;
using RAGMovieAppSK.Configuration;

namespace RAGMovieAppSK.Services.ChatProviders;

/// <summary>
/// Wires Google Gemini as the chat completion provider. Selected when Rag:ChatProvider = "Gemini".
/// Requires Rag:Gemini:ApiKey (get one from https://aistudio.google.com/apikey); model id defaults to
/// "gemini-2.5-flash" via Rag:Gemini:ModelId. This is a hosted API, unlike Ollama - no local model pull
/// or local compute needed, and Gemini 2.5 Flash supports tool calling natively (see
/// RagOptions.EnableFunctionCalling).
/// </summary>
public class GeminiChatProvider : IChatProviderConfigurator
{
    public string ProviderName => "Gemini";

    public void Configure(IKernelBuilder kernelBuilder, RagOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Gemini.ApiKey))
        {
            throw new InvalidOperationException(
                "Rag:Gemini:ApiKey is required to use the Gemini chat provider. " +
                "Get a free key from https://aistudio.google.com/apikey and set it in appsettings.json " +
                "(or an environment variable / user secret - avoid committing it).");
        }

        var modelId = string.IsNullOrWhiteSpace(options.Gemini.ModelId) ? "gemini-2.5-flash" : options.Gemini.ModelId;

        kernelBuilder.Services.AddGoogleAIGeminiChatCompletion(
            modelId: modelId,
            apiKey: options.Gemini.ApiKey
        );
    }
}

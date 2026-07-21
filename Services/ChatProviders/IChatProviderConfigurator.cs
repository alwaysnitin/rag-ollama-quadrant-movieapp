using Microsoft.SemanticKernel;
using RAGMovieAppSK.Configuration;

namespace RAGMovieAppSK.Services.ChatProviders;

/// <summary>
/// Wires one LLM's chat completion service into the Semantic Kernel builder. RagChatService and
/// FileIndexService only depend on Semantic Kernel's IChatCompletionService/IEmbeddingGenerator
/// abstractions, never on a specific provider, so swapping chat providers is purely a matter of which
/// configurator Program.cs picks based on Rag:ChatProvider - no other code needs to change.
///
/// To add another provider (OpenAI, Azure OpenAI, Anthropic, ...): implement this interface in its own
/// file under Services/ChatProviders, then add an instance to the provider list in Program.cs.
/// </summary>
public interface IChatProviderConfigurator
{
    /// <summary>Name matched case-insensitively against Rag:ChatProvider (e.g. "Ollama", "Gemini").</summary>
    string ProviderName { get; }

    /// <summary>Registers this provider's IChatCompletionService on the kernel builder.</summary>
    void Configure(IKernelBuilder kernelBuilder, RagOptions options);
}

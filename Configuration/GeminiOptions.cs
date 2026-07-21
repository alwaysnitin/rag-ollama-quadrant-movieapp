namespace RAGMovieAppSK.Configuration;

/// <summary>
/// Settings specific to the Google Gemini chat provider, bound from "Rag:Gemini". Only used when
/// Rag:ChatProvider is "Gemini" - see Services/ChatProviders/GeminiChatProvider.cs.
/// </summary>
public class GeminiOptions
{
    /// <summary>API key from Google AI Studio: https://aistudio.google.com/apikey</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Gemini model id, e.g. "gemini-2.5-flash".</summary>
    public string ModelId { get; set; } = "gemini-2.5-flash";
}

namespace LiveCaptioner.Services.Speech;

public sealed record OpenAIRealtimeOptions(
    string LanguageCode,
    string Instructions,
    TimeSpan CommitInterval);

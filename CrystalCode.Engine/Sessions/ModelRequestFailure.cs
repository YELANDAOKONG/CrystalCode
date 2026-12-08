namespace CrystalCode.Engine.Sessions;

internal static class ModelRequestFailure
{
    public static string Describe(Exception exception) => exception switch
    {
        OperationCanceledException => "the model request timed out.",
        _ when string.IsNullOrWhiteSpace(exception.Message) => "the model request failed.",
        _ => exception.Message
    };
}

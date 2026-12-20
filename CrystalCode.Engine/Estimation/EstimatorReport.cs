using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Estimation;

internal static class EstimatorReport
{
    public static TranscriptDocument Build(EstimatorStatus status, IReadOnlyList<EstimatorSelection> choices)
    {
        List<IReadOnlyList<string>> summary =
        [
            ["Model", $"{status.Provider} / {status.Model}"],
            ["Active", status.Active.ToString()]
        ];
        if (status.Active != status.Resolved)
        {
            summary.Add(["Resolved", status.Resolved.ToString()]);
        }

        if (status.RestartRequired)
        {
            summary.Add(["Next launch", status.Configured.ToString()]);
        }

        var rows = choices.Select(item => (IReadOnlyList<string>)[item.ToString(), Describe(item)]).ToArray();
        return new TranscriptDocument("Token estimators",
        [
            new("keyValues", [], summary, [], 0),
            new("table", ["Choice", "Method"], rows, [], 0),
            new("paragraph", [], [], ["Use /estimator <choice> to save a selection for the next launch."], 0)
        ]);
    }

    private static string Describe(EstimatorSelection item) => item.Type switch
    {
        "plugin" => "Plugin estimator",
        "auto" => "Use the provider when available, otherwise classic",
        "provider" => "Request the provider estimator and report fallback",
        _ when item.Name == "default" => "Follow the product default (currently classic)",
        _ when item.Name == "adaptive" => "Learn from measured text replies",
        _ when item.Name == "heuristic" => "Use language and code patterns",
        _ => "Four ASCII characters or one non-ASCII scalar per token"
    };
}

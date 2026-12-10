using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Prompts;

internal sealed record ResourceDescriptionContext(ResourceKind Kind, string Question)
{
    public string KindName => ResourceKinds.Word(Kind);

    public string DefaultRequest => Kind == ResourceKind.Image
        ? ImageDescriptionPrompt.DescribeRequest
        : $"Describe this {KindName}.";

    public string Request => Question.Length == 0 ? DefaultRequest : "Question: " + Question;
}

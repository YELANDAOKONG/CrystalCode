using Spectre.Console;
using Spectre.Console.Rendering;

using CrystalCode.Display.Paint;

namespace CrystalCode.Terminal.Approvals;

/// <summary>Retained approval cards pick up the current border on each repaint.</summary>
internal sealed class ApprovalWidget : IRenderable
{
    private readonly Panel _panel;
    private readonly IRenderable _padded;

    internal ApprovalWidget(Panel panel)
    {
        _panel = panel;
        _padded = new Padder(panel, new Padding(2, 0, 0, 0));
    }

    public Measurement Measure(RenderOptions options, int maxWidth) => _padded.Measure(options, maxWidth);

    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        _panel.BorderStyle = Style.Parse(Theme.Semantic("approvalBorder", Theme.Chrome));
        return _padded.Render(options, maxWidth);
    }
}

using Crystal.Chat;
using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

/// <summary>Shares numbering across a session while limiting what each turn can send.</summary>
internal sealed class TurnResources
{
    private readonly SessionResources _session;
    private readonly IDictionary<int, ImageAttachment>? _childImages;
    private readonly ResourceTrimSettings? _trim;
    private readonly ResourceTrimmer _trimmer;
    private readonly bool _acceptsImages;
    private readonly Dictionary<(ResourceKind Kind, int Number), MultimodalContent> _resources = [];

    public TurnResources(IDictionary<int, ImageAttachment> images)
    {
        _session = new SessionResources(images);
        _trimmer = new ResourceTrimmer();
        _acceptsImages = true;
    }

    public TurnResources(SessionResources session, ResourceTrimmer trimmer, ResourceTrimSettings trim,
        bool acceptsImages, ResourceLimits limits)
    {
        _session = session;
        _trimmer = trimmer;
        _trim = trim;
        _acceptsImages = acceptsImages;
        _resources = session.ResourceSnapshot()
            .Where(pair => ResourceFile.InlineDetails(pair.Value).Source.Length <= limits.GetMaximumAttachmentBytes(pair.Key.Kind))
            .ToDictionary();
    }

    public TurnResources(SessionResources session, IDictionary<int, ImageAttachment> childImages,
        ResourceTrimSettings trim, bool acceptsImages)
    {
        _session = session;
        _childImages = childImages;
        _trimmer = new ResourceTrimmer();
        _trim = trim;
        _acceptsImages = acceptsImages;
    }

    public int ReserveImageNumber() => _session.ReserveImageNumber();

    public void AddImage(ImageAttachment image)
    {
        _childImages?.Add(image.Number, image);
        _session.AddImage(image);
    }

    public RequestAttachments Select(IReadOnlyList<ChatItem> outbound)
    {
        if (_childImages is not null)
        {
            return new RequestAttachments(_acceptsImages
                ? _trimmer.Apply(outbound, new Dictionary<int, ImageAttachment>(_childImages), _trim!)
                : new Dictionary<int, ImageAttachment>());
        }

        var images = _acceptsImages ? _session.ImageSnapshot() : new Dictionary<int, ImageAttachment>();
        return _trim is null ? new RequestAttachments(images) : _trimmer.Apply(outbound, images, _resources, _trim);
    }
}

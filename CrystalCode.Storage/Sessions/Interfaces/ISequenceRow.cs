namespace CrystalCode.Storage.Sessions.Interfaces;

/// <summary>
/// An ordered row whose content digest lets a save rewrite only the rows from
/// the first one that changed.
/// </summary>
public interface ISequenceRow : ISessionOwned
{
    int Position { get; set; }

    long Hash { get; set; }
}

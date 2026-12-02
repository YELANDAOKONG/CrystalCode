namespace CrystalCode.Storage.Sessions.Interfaces;

/// <summary>A row that belongs to one session and is removed with it.</summary>
public interface ISessionOwned
{
    string SessionId { get; set; }
}

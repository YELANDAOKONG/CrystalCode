namespace CrystalCode.Engine.Tools.Resources;

/// <summary>A local resource failed a viewing or description tool's input checks.</summary>
internal sealed class ResourceInputException(string message) : Exception(message);

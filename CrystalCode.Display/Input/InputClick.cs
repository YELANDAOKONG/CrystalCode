using CrystalCode.Display.Input.Interfaces;

namespace CrystalCode.Display.Input;

/// <summary>Unmodified left press in zero-based screen cells.</summary>
public sealed record InputClick(int Column, int Row) : IInputEvent;

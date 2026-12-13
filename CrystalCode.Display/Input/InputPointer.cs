using CrystalCode.Display.Input.Interfaces;

namespace CrystalCode.Display.Input;

/// <summary>Button motion, release or right press in zero-based terminal cells.</summary>
internal sealed record InputPointer(int Column, int Row, bool Released = false, bool Right = false) : IInputEvent;

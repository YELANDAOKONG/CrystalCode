namespace CrystalCode.Display.Transcript;

/// <summary>One grapheme in message-relative terminal columns and original UTF-16 offsets.</summary>
internal readonly record struct SelectionCell(int Row, int Column, int Limit, int Start, int End);

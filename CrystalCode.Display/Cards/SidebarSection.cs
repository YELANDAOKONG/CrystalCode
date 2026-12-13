namespace CrystalCode.Display.Cards;

internal sealed record SidebarSection(string Title, params (string Label, string Value)[] Fields);

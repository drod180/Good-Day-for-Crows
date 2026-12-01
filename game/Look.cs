using System.Collections.Generic;
using Godot;

namespace Crows.Game;

/// <summary>
/// How the game looks: one palette, one theme for every control, and the drawn icons.
/// Dark iron panels edged in dull gold, parchment-coloured text, headings in a book serif.
/// </summary>
public static class Look
{
    public static readonly Color Ink = new(0.075f, 0.078f, 0.090f);
    public static readonly Color Panel = new(0.105f, 0.110f, 0.125f, 0.97f);
    public static readonly Color Raised = new(0.155f, 0.160f, 0.180f);
    public static readonly Color Hover = new(0.215f, 0.215f, 0.230f);
    public static readonly Color Edge = new(0.30f, 0.29f, 0.27f);
    public static readonly Color Gold = new(0.83f, 0.68f, 0.36f);
    public static readonly Color GoldDim = new(0.50f, 0.42f, 0.25f);
    public static readonly Color Parchment = new(0.91f, 0.88f, 0.80f);
    public static readonly Color Faint = new(0.91f, 0.88f, 0.80f, 0.62f);
    public static readonly Color Blood = new(0.95f, 0.45f, 0.38f);
    public static readonly Color Good = new(0.62f, 0.86f, 0.58f);

    public static readonly Font Heading = new SystemFont
    {
        FontNames = new[] { "Palatino Linotype", "Book Antiqua", "Constantia", "Georgia", "Times New Roman", "serif" },
        FontWeight = 600,
    };

    public static readonly Font Body = new SystemFont
    {
        FontNames = new[] { "Segoe UI", "Verdana", "Noto Sans", "sans-serif" },
    };

    public static Color Rarity(string rarity) => rarity switch
    {
        "rare" => new Color(0.95f, 0.75f, 0.30f),
        "uncommon" => new Color(0.50f, 0.72f, 0.95f),
        _ => new Color(0.62f, 0.62f, 0.60f),
    };

    public static Color Faction(string? faction) => faction switch
    {
        "crown" => new Color(0.55f, 0.70f, 0.98f),
        "grave" => new Color(0.72f, 0.60f, 0.92f),
        "horde" => new Color(0.60f, 0.85f, 0.45f),
        _ => Parchment,
    };

    public static StyleBoxFlat Box(Color fill, Color border, int width = 1, int radius = 4, int padX = 0, int padY = 0)
    {
        var box = new StyleBoxFlat { BgColor = fill, BorderColor = border };
        box.SetBorderWidthAll(width);
        box.SetCornerRadiusAll(radius);
        box.ContentMarginLeft = box.ContentMarginRight = padX;
        box.ContentMarginTop = box.ContentMarginBottom = padY;
        return box;
    }

    /// <summary>The frame of a whole screen: menu, lobby, planning, results.</summary>
    public static StyleBoxFlat Screen()
    {
        StyleBoxFlat box = Box(Panel, GoldDim, 1, 6);
        box.BorderWidthTop = 3;
        box.ShadowColor = new Color(0, 0, 0, 0.55f);
        box.ShadowSize = 24;
        return box;
    }

    /// <summary>A card inside a screen, with a coloured strip along its top.</summary>
    public static StyleBoxFlat Card(Color accent, bool dim = false)
    {
        StyleBoxFlat box = Box(dim ? new Color(0.12f, 0.125f, 0.14f) : Raised, Edge, 1, 4);
        box.BorderWidthTop = 3;
        box.BorderColor = accent;
        return box;
    }

    /// <summary>Marks a button as the one thing to press on its screen: solid gold.</summary>
    public static Button Primary(Button button)
    {
        button.AddThemeStyleboxOverride("normal", Box(Gold, Gold, 1, 4, 18, 6));
        button.AddThemeStyleboxOverride("hover", Box(Gold.Lightened(0.18f), Gold, 1, 4, 18, 6));
        button.AddThemeStyleboxOverride("pressed", Box(GoldDim, Gold, 1, 4, 18, 6));
        button.AddThemeStyleboxOverride("disabled", Box(new Color(GoldDim, 0.3f), new Color(GoldDim, 0.4f), 1, 4, 18, 6));
        foreach (string colour in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
            button.AddThemeColorOverride(colour, Ink);
        button.AddThemeColorOverride("font_disabled_color", new Color(1, 1, 1, 0.35f));
        return button;
    }

    /// <summary>Strips a button down to its words: gold when chosen, brighter under the mouse.</summary>
    public static Button Link(Button button)
    {
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
            button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        button.AddThemeColorOverride("font_color", Parchment);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Gold);
        button.AddThemeColorOverride("font_hover_pressed_color", Gold);
        button.Alignment = HorizontalAlignment.Left;
        button.FocusMode = Control.FocusModeEnum.None;
        return button;
    }

    public static Theme Build()
    {
        var theme = new Theme { DefaultFont = Body, DefaultFontSize = 16 };

        foreach (string type in new[] { "Button", "OptionButton" })
        {
            theme.SetStylebox("normal", type, Box(Raised, Edge, 1, 4, 12, 5));
            theme.SetStylebox("hover", type, Box(Hover, GoldDim, 1, 4, 12, 5));
            theme.SetStylebox("pressed", type, Box(new Color(0.36f, 0.29f, 0.14f), Gold, 1, 4, 12, 5));
            theme.SetStylebox("hover_pressed", type, Box(new Color(0.42f, 0.34f, 0.17f), Gold, 1, 4, 12, 5));
            theme.SetStylebox("disabled", type, Box(new Color(0.12f, 0.12f, 0.13f, 0.7f), new Color(0.2f, 0.2f, 0.2f), 1, 4, 12, 5));
            theme.SetStylebox("focus", type, new StyleBoxEmpty());
            theme.SetColor("font_color", type, Parchment);
            theme.SetColor("font_hover_color", type, Colors.White);
            theme.SetColor("font_pressed_color", type, new Color(1, 0.93f, 0.75f));
            theme.SetColor("font_hover_pressed_color", type, new Color(1, 0.95f, 0.8f));
            theme.SetColor("font_disabled_color", type, new Color(1, 1, 1, 0.28f));
        }

        theme.SetStylebox("panel", "PanelContainer", Box(new Color(0.09f, 0.095f, 0.11f, 0.90f), Edge, 1, 4));
        theme.SetStylebox("panel", "PopupMenu", Box(new Color(0.12f, 0.125f, 0.14f), GoldDim, 1, 4, 4, 4));
        theme.SetStylebox("hover", "PopupMenu", Box(Hover, Hover, 0, 2));
        theme.SetColor("font_color", "PopupMenu", Parchment);
        theme.SetStylebox("panel", "TooltipPanel", Box(new Color(0.06f, 0.06f, 0.07f), GoldDim, 1, 3, 8, 5));
        theme.SetColor("font_color", "TooltipLabel", Parchment);

        theme.SetStylebox("normal", "LineEdit", Box(new Color(0.06f, 0.065f, 0.075f), Edge, 1, 4, 10, 5));
        theme.SetStylebox("focus", "LineEdit", Box(new Color(0.06f, 0.065f, 0.075f), Gold, 1, 4, 10, 5));
        theme.SetColor("font_color", "LineEdit", Parchment);

        theme.SetColor("font_color", "Label", Parchment);
        theme.SetColor("font_color", "CheckBox", Parchment);
        theme.SetColor("font_hover_color", "CheckBox", Colors.White);
        theme.SetColor("font_pressed_color", "CheckBox", new Color(1, 0.9f, 0.65f));
        theme.SetStylebox("focus", "CheckBox", new StyleBoxEmpty());

        theme.SetStylebox("background", "ProgressBar", Box(new Color(0.05f, 0.05f, 0.06f), Edge, 1, 3));
        theme.SetStylebox("fill", "ProgressBar", Box(Gold, Gold, 0, 3));

        theme.SetStylebox("separator", "HSeparator", new StyleBoxLine { Color = new Color(GoldDim, 0.55f), Thickness = 1, GrowBegin = 0, GrowEnd = 0 });
        theme.SetConstant("separation", "HSeparator", 9);
        return theme;
    }

    // ---- Icons ----------------------------------------------------------------------------
    // Drawn as white SVG shapes in res://art, so one drawing can be tinted any colour.

    private static readonly Dictionary<string, Texture2D> Icons = new();

    public static Texture2D Icon(string name)
    {
        if (Icons.TryGetValue(name, out Texture2D? known)) return known;
        var image = new Image();
        string svg = FileAccess.GetFileAsString($"res://art/{name}.svg");
        // Drawn at 64 units; rendered at three times that so it stays sharp when shown large.
        Texture2D texture = svg != "" && image.LoadSvgFromString(svg, 3) == Error.Ok
            ? ImageTexture.CreateFromImage(image)
            : new PlaceholderTexture2D { Size = new Vector2(64, 64) };
        Icons[name] = texture;
        return texture;
    }

    public static TextureRect Picture(string name, int size, Color? tint = null) => new()
    {
        Texture = Icon(name),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        CustomMinimumSize = new Vector2(size, size),
        Modulate = tint ?? Parchment,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
    };

    public static string OfferIcon(Crows.Sim.OfferKind kind) => kind switch
    {
        Crows.Sim.OfferKind.Upgrade => "upgrade",
        Crows.Sim.OfferKind.Doctrine => "doctrine",
        Crows.Sim.OfferKind.Relic => "relic",
        Crows.Sim.OfferKind.Hero => "hero",
        _ => "line",
    };
}

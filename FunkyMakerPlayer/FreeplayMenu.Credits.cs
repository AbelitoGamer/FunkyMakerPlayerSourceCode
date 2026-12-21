using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Credits screen: a header, one card per person (their sticker as the avatar, slapped in with the
/// loading screen's sticker sound), then panels for Funky Maker, assets and libraries.
/// Laid out on a 1180×660 design box scaled to fit the screen. Edit the data below to change it.
/// </summary>
public partial class FreeplayMenu
{
    private readonly record struct CreditPerson(string Name, string Role, string Detail, string? Url, string Sticker, Color Accent);
    private readonly record struct CreditLine(string Text, string? Url);

    private static readonly CreditPerson[] CreditPeople =
    {
        new("Just Fenix", "MAIN DEVELOPER", "@thisisankush", "https://github.com/Thisisfenix", "AnkushSticker1", new Color(110, 165, 235)),
        new("AbelitoGamer", "CONTRIBUTOR", "@abelitogamer", "https://github.com/AbelitoGamer", "AbelitoSticker2", new Color(70, 200, 95)),
        new("AnnaHolOl", "SPECIAL THANKS", "Ideas & Testing", null, "AnnaSticker2", new Color(225, 125, 205)),
    };

    private static readonly CreditLine[] CreditFunkyMaker =
    {
        new("by KinGamesCreator", null),
        new("Android - Google Play", "https://play.google.com/store/apps/details?id=com.kingamescreator.fnmm"),
        new("iOS - App Store", "https://apps.apple.com/app/funky-maker-mobile/id6761866418"),
    };

    private static readonly CreditLine[] CreditAssets =
    {
        new("Online menu music: Portraits of Kings & Jazzroom", null),
        new("(Duck Game OST) - superjoebob", null),
        new("UI sounds: Mii Maker / Tomodachi Life (Nintendo)", null),
        new("UI icons by Icons8 - icons8.com", "https://icons8.com"),
        new("Star rating: osu!mania difficulty calculator (ppy/osu, MIT)", "https://github.com/ppy/osu"),
        new("Sticker sounds: Friday Night Funkin' (The Funkin' Crew)", null),
    };

    /// <summary>"Built with": libraries, then tools / agents (one entry each).</summary>
    private static readonly string[] CreditBuiltWith =
    {
        "MonoGame", "MonoGame.Extended", "FontStashSharp", "NVorbis", "NLayer",
        "ImageSharp", "SharpCompress", "DiscordRichPresence",
    };
    private static readonly string[] CreditBuiltWithAgents =
    {
        "Claude (Anthropic)",
        "Gemini (Google)",
    };

    private static string? _creditsAssetsRoot;
    private static bool _creditsAssetsRootResolved;
    private long _creditsOpenedAt = -1;
    private int  _creditsSlapsPlayed;

    private void DrawCredits(SpriteBatch sb, int sw, int sh, float alpha)
    {
        // Timing for the avatar slaps (restarts each time the screen opens).
        long now = Environment.TickCount64;
        if (_creditsOpenedAt < 0) { _creditsOpenedAt = now; _creditsSlapsPlayed = 0; }
        float t = (now - _creditsOpenedAt) / 1000f;

        if (!_creditsAssetsRootResolved)
        {
            _creditsAssetsRoot = Game1.FindAssetsRoot();
            _creditsAssetsRootResolved = true;
        }
        IReadOnlyDictionary<string, Texture2D>? stickers = null;
        if (_graphicsDevice != null)
            stickers = StickerCover.GetStickers(_graphicsDevice, _creditsAssetsRoot);

        // Background + two big faint stickers in the corners.
        DrawRect(sb, 0, 0, sw, sh, new Color(12, 10, 22) * alpha);
        if (stickers != null)
        {
            DrawSticker(sb, stickers, "AnkushSticker3", new Vector2(sw * 0.06f, sh * 0.9f), sh * 0.55f, -0.35f, 0.06f * alpha);
            DrawSticker(sb, stickers, "AnnaSticker1", new Vector2(sw * 0.95f, sh * 0.1f), sh * 0.5f, 0.3f, 0.06f * alpha);
            DrawSticker(sb, stickers, "AbelitoSticker1", new Vector2(sw * 0.97f, sh * 0.92f), sh * 0.42f, -0.15f, 0.05f * alpha);
        }

        // Design box 1180×660, scaled to fit.
        const float BW = 1180f, BH = 660f;
        float k = Math.Min(sw * 0.96f / BW, sh * 0.96f / BH);
        float ox = (sw - BW * k) / 2f, oy = (sh - BH * k) / 2f;
        Rectangle R(float x, float y, float w, float h) => new((int)(ox + x * k), (int)(oy + y * k), (int)(w * k), (int)(h * k));
        int F(float px) => Math.Max(8, (int)MathF.Round(px * k));
        Point pointer = _lastPointerPos;
        _creditLinks.Clear();

        // ── Header ──
        var head = R(0, 0, BW, 84);
        DrawFit(sb, "CREDITS", head.Center.X, head.Y, F(46), head.Width, new Color(255, 215, 0) * alpha, shadow: true);
        DrawFit(sb, "Funky Maker Player", head.Center.X, head.Y + (int)(52 * k), F(20), head.Width, new Color(255, 80, 150) * alpha);
        int divY = head.Y + (int)(84 * k);
        int divW = (int)(360 * k);
        DrawRect(sb, head.Center.X - divW / 2, divY, divW, Math.Max(1, (int)(2 * k)), new Color(200, 40, 100) * alpha);
        DrawRect(sb, head.Center.X - divW / 2 - (int)(16 * k), divY - (int)(1 * k), (int)(8 * k), Math.Max(2, (int)(4 * k)), new Color(255, 215, 0) * alpha);
        DrawRect(sb, head.Center.X + divW / 2 + (int)(8 * k), divY - (int)(1 * k), (int)(8 * k), Math.Max(2, (int)(4 * k)), new Color(255, 215, 0) * alpha);

        // ── People ──
        float cardW = (BW - 40f) / 3f;
        for (int i = 0; i < CreditPeople.Length; i++)
        {
            var p = CreditPeople[i];
            var card = R(i * (cardW + 20f), 106, cardW, 166);
            bool hover = p.Url != null && card.Contains(pointer);
            DrawPanel(sb, card, p.Accent, alpha, hover);
            if (p.Url != null)
                _creditLinks.Add(new ClickableLink { Bounds = card, Url = p.Url, IsHovered = hover });

            // Avatar: slaps in one after another, then bobs gently.
            float appear = 0.18f + i * 0.14f;
            float at = t - appear;
            if (at >= 0f && _creditsSlapsPlayed <= i && alpha > 0.5f)
            {
                _creditsSlapsPlayed = i + 1;
                StickerCover.PlaySound(_creditsAssetsRoot);
            }
            if (at >= 0f && stickers != null)
            {
                float pop = Math.Clamp(at / 0.1f, 0f, 1f);
                float scale = 1f + 0.3f * (1f - pop) * (1f - pop);
                float rot = (i % 2 == 0 ? -0.09f : 0.08f) + MathF.Sin(t * 1.6f + i * 1.3f) * 0.03f;
                if (hover) scale *= 1.06f;
                var center = new Vector2(card.X + 80 * k, card.Center.Y + 4 * k);
                DrawSticker(sb, stickers, p.Sticker, center + new Vector2(3 * k, 5 * k), 104 * k * scale, rot, 0.35f * alpha, shadow: true);
                DrawSticker(sb, stickers, p.Sticker, center, 104 * k * scale, rot, alpha);
            }

            int tx = card.X + (int)(168 * k);
            int tw = card.Right - tx - (int)(14 * k);
            int ty = card.Y + (int)(38 * k);
            DrawFitLeft(sb, p.Role, tx, ty, F(14), tw, Color.Lerp(p.Accent, Color.White, 0.25f) * alpha);
            DrawFitLeft(sb, p.Name, tx, ty + (int)(24 * k), F(27), tw, Color.White * alpha);
            Color detail = p.Url != null
                ? (hover ? new Color(255, 215, 0) : new Color(0, 180, 255))
                : Color.White * 0.6f;
            var dsz = DrawFitLeft(sb, p.Detail, tx, ty + (int)(64 * k), F(17), tw, detail * alpha);
            if (p.Url != null)
                DrawRect(sb, tx, ty + (int)(64 * k) + (int)dsz.Y + 1, (int)dsz.X, 1, detail * (0.6f * alpha));
        }

        // ── Funky Maker + assets ──
        var left = R(0, 294, 450, 222);
        var right = R(470, 294, BW - 470, 222);
        DrawPanel(sb, left, new Color(255, 215, 0), alpha, false);
        DrawPanel(sb, right, new Color(0, 180, 255), alpha, false);
        DrawSection(sb, left, "BASED ON FUNKY MAKER", CreditFunkyMaker, k, F(18), F(17), alpha, pointer);
        DrawSection(sb, right, "MUSIC, SOUNDS & ART", CreditAssets, k, F(18), F(15), alpha, pointer);

        // ── Built with ──
        var built = R(0, 536, BW, 82);
        DrawPanel(sb, built, new Color(255, 80, 150), alpha, false);
        DrawFitLeft(sb, "BUILT WITH", built.X + (int)(22 * k), built.Y + (int)(14 * k), F(18), built.Width, new Color(255, 215, 0) * alpha);
        DrawFitLeft(sb, string.Join("  /  ", CreditBuiltWith), built.X + (int)(22 * k), built.Y + (int)(40 * k), F(15),
            built.Width - (int)(44 * k), Color.White * (0.75f * alpha));
        string agents = string.Join("  /  ", CreditBuiltWithAgents);
        var asz = MeasureText(agents, F(15));
        DrawText(sb, agents, new Vector2(built.Right - (int)(22 * k) - asz.X, built.Y + (int)(14 * k)), new Color(255, 80, 150) * alpha, F(15));

        // ── Close hint ──
        string close = UI.PointerInput.IsTouch ? "Tap anywhere to close" : "ENTER / ESC or click to close";
        var foot = R(0, 632, BW, 28);
        DrawFit(sb, close, foot.Center.X, foot.Y, F(15), foot.Width, Color.White * ((0.45f + 0.15f * MathF.Sin(t * 3f)) * alpha));
    }

    /// <summary>Forgets the open time so the avatars slap in again next time the credits open.</summary>
    private void ResetCreditsAnimation() => _creditsOpenedAt = -1;

    private void DrawPanel(SpriteBatch sb, Rectangle r, Color accent, float alpha, bool hover)
    {
        DrawRect(sb, r.X + 4, r.Y + 6, r.Width, r.Height, Color.Black * (0.35f * alpha));
        DrawRect(sb, r.X, r.Y, r.Width, r.Height, (hover ? new Color(34, 30, 54) : new Color(24, 21, 40)) * (0.96f * alpha));
        DrawRect(sb, r.X, r.Y, r.Width, Math.Max(3, r.Height / 40), accent * alpha);
        Color border = (hover ? accent : Color.White * 0.1f) * alpha;
        DrawRect(sb, r.X, r.Bottom - 1, r.Width, 1, border);
        DrawRect(sb, r.X, r.Y, 1, r.Height, border);
        DrawRect(sb, r.Right - 1, r.Y, 1, r.Height, border);
    }

    private void DrawSection(SpriteBatch sb, Rectangle r, string title, CreditLine[] lines, float k, int titleSize, int lineSize,
        float alpha, Point pointer)
    {
        int x = r.X + (int)(22 * k);
        int w = r.Width - (int)(44 * k);
        int y = r.Y + (int)(16 * k);
        DrawFitLeft(sb, title, x, y, titleSize, w, new Color(255, 215, 0) * alpha);
        y += (int)(36 * k);
        int step = (int)Math.Min(28 * k, (r.Bottom - (int)(12 * k) - y) / (float)Math.Max(1, lines.Length));
        foreach (var line in lines)
        {
            var sz = MeasureFit(line.Text, lineSize, w);
            var bounds = new Rectangle(x, y, (int)sz.size.X, (int)sz.size.Y);
            bool hover = line.Url != null && bounds.Contains(pointer);
            Color col = line.Url == null ? Color.White * 0.8f
                : hover ? new Color(255, 215, 0) : new Color(0, 180, 255);
            DrawText(sb, Safe(line.Text), new Vector2(x, y), col * alpha, sz.fontSize);
            if (line.Url != null)
            {
                DrawRect(sb, x, y + (int)sz.size.Y + 1, (int)sz.size.X, 1, col * (0.6f * alpha));
                _creditLinks.Add(new ClickableLink { Bounds = bounds, Url = line.Url, IsHovered = hover });
            }
            y += step;
        }
    }

    private void DrawSticker(SpriteBatch sb, IReadOnlyDictionary<string, Texture2D> stickers, string name, Vector2 center,
        float height, float rot, float alpha, bool shadow = false)
    {
        if (!stickers.TryGetValue(name, out var tex) || tex.IsDisposed || alpha <= 0f) return;
        sb.Draw(tex, center, null, (shadow ? Color.Black : Color.White) * alpha, rot,
            new Vector2(tex.Width / 2f, tex.Height / 2f), height / tex.Height, SpriteEffects.None, 0f);
    }

    /// <summary>Largest size up to <paramref name="fontSize"/> at which the text fits in <paramref name="maxW"/>.</summary>
    private (int fontSize, Vector2 size) MeasureFit(string text, int fontSize, int maxW)
    {
        text = Safe(text);
        var sz = MeasureText(text, fontSize);
        while (fontSize > 8 && sz.X > maxW)
        {
            fontSize--;
            sz = MeasureText(text, fontSize);
        }
        return (fontSize, sz);
    }

    private Vector2 DrawFitLeft(SpriteBatch sb, string text, int x, int y, int fontSize, int maxW, Color color)
    {
        var (size, sz) = MeasureFit(text, fontSize, maxW);
        DrawText(sb, Safe(text), new Vector2(x, y), color, size);
        return sz;
    }

    private void DrawFit(SpriteBatch sb, string text, int centerX, int y, int fontSize, int maxW, Color color, bool shadow = false)
    {
        var (size, sz) = MeasureFit(text, fontSize, maxW);
        var pos = new Vector2(centerX - sz.X / 2f, y);
        if (shadow) DrawText(sb, Safe(text), pos + new Vector2(3, 3), new Color(200, 40, 100) * (color.A / 255f), size);
        DrawText(sb, Safe(text), pos, color, size);
    }
}

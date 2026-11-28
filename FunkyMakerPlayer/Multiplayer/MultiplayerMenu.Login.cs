#nullable enable
using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace FunkyMakerPlayer.Multiplayer
{
    /// <summary>
    /// The Discord login window (owner's request, 2026-11-28). Every way of logging in opens it:
    /// first it says what is about to happen (CONTINUE WITH DISCORD / CANCEL), then waits for the
    /// browser, then shows the account Discord answered with (picture, name, @username) and asks
    /// whether it's the right one. YES saves the session (<see cref="DiscordLogin.Confirm"/>); NO
    /// forgets it (<see cref="DiscordLogin.Reject"/>: nothing was saved, so the login is undone).
    /// Mouse / touch buttons; ESC (Android back) closes it like CANCEL / NO.
    /// </summary>
    public partial class MultiplayerMenu
    {
        private bool _loginDialogOpen;

        /// <summary>Opens the login window (does nothing when already logged in).</summary>
        private void OpenLoginDialog()
        {
            if (MultiplayerSettings.Instance.IsLoggedIn) return;
            if (TextFieldActive) EndTextField();
            var login = DiscordLogin.Instance;
            if (login.State == DiscordLogin.LoginState.Failed) login.Cancel(); // start over from the explanation
            _loginDialogOpen = true;
            _inputCooldown = INPUT_COOLDOWN_TIME;
        }

        private void CloseLoginDialog()
        {
            var login = DiscordLogin.Instance;
            if (login.State == DiscordLogin.LoginState.Confirming) login.Reject();
            else if (login.Busy || login.State == DiscordLogin.LoginState.Failed) login.Cancel();
            _loginDialogOpen = false;
            _inputCooldown = INPUT_COOLDOWN_TIME;
        }

        /// <summary>Input while the window is open (it takes all of it).</summary>
        private void UpdateLoginDialog(KeyboardState kb, MouseState mouse)
        {
            if (_inputCooldown > 0f) return;
            var login = DiscordLogin.Instance;
            string? clicked = ClickedHit(mouse);
            if (IsKeyPressed(kb, Keys.Escape) || clicked == "login-cancel")
            {
                CloseLoginDialog();
                return;
            }
            switch (clicked)
            {
                case "login-continue":
                    login.Start();
                    break;
                case "login-reopen":
                    if (!string.IsNullOrEmpty(login.LoginUrl)) PlatformShare.OpenUrl(login.LoginUrl);
                    break;
                case "login-yes":
                    login.Confirm();
                    _loginDialogOpen = false;
                    _username = MultiplayerSettings.Instance.Username;
                    ShowInfo($"Logged in as {MultiplayerSettings.Instance.AccountName}.");
                    break;
                case "login-no":
                    login.Reject();
                    _loginDialogOpen = false;
                    ShowInfo("Not logged in. To use another Discord account, switch accounts on discord.com in your browser, then log in again.", 9f);
                    break;
                default:
                    return;
            }
            _inputCooldown = INPUT_COOLDOWN_TIME;
        }

        private void DrawLoginDialog(SpriteBatch sb, SpriteFont font, Texture2D pixel, int sw, int sh)
        {
            float uiScale = GetUiScale(sw, sh);
            var login = DiscordLogin.Instance;
            var account = login.PendingAccount;
            bool confirming = login.State == DiscordLogin.LoginState.Confirming && account != null;
            bool waiting = login.State is DiscordLogin.LoginState.Starting or DiscordLogin.LoginState.Waiting;
            bool failed = login.State == DiscordLogin.LoginState.Failed;
            Color discord = new(88, 101, 242);

            sb.Draw(pixel, new Rectangle(0, 0, sw, sh), Color.Black * 0.7f);
            int w = Math.Min(Px(560, uiScale), sw - 32);
            int h = Math.Min(sh - 32, Px(confirming ? 330 : 230, uiScale, confirming ? 250 : 180));
            int x = (sw - w) / 2, y = (sh - h) / 2;
            DrawPanel(sb, pixel, x, y, w, h, BG_MEDIUM, discord, 2, discord);
            Hit("login-panel", new Rectangle(x, y, w, h)); // clicks on the panel don't reach the screen below
            int pad = Px(24, uiScale, 14);
            int titleF = FontPx(22, uiScale, 15, 30);
            int textF = FontPx(15, uiScale, 11, 21);
            int cy = y + pad;

            string title = confirming ? "IS THIS YOUR ACCOUNT?" : failed ? "LOGIN FAILED" : "LOG IN WITH DISCORD";
            DrawCenteredTextInPanel(sb, font, title, x, cy, w, failed ? ACCENT_ERROR : Color.Lerp(discord, Color.White, 0.35f), titleF, shadow: true);
            cy += (int)MeasureText(font, "Ag", titleF).Y + Px(14, uiScale, 8);

            if (confirming)
            {
                // Picture, display name (in your colour) and the unique @username.
                int av = Px(84, uiScale, 56);
                DrawAvatar(sb, font, account!.Avatar, new Rectangle(x + (w - av) / 2, cy, av, av), MultiplayerSettings.Instance.PlayerColorHue, account.Username, _fadeAlpha);
                cy += av + Px(10, uiScale, 6);
                int nameF = FontPx(20, uiScale, 14, 28);
                DrawCenteredTextInPanel(sb, font, TruncateToWidth(font, account.Username, w - pad * 2, nameF), x, cy, w, TEXT_PRIMARY, nameF, shadow: true);
                cy += (int)MeasureText(font, "Ag", nameF).Y + Px(2, uiScale);
                DrawCenteredTextInPanel(sb, font, TruncateToWidth(font, "@" + account.DiscordUsername, w - pad * 2, textF), x, cy, w, TEXT_SECONDARY, textF);
            }
            else
            {
                string body = failed
                    ? login.Message
                    : waiting
                        ? (string.IsNullOrEmpty(login.Message) ? "Opening Discord..." : login.Message)
                        : "You're about to log in with your Discord account. Your browser will open Discord's page: approve it there and come back. FunkyMaker only gets your Discord name and picture.";
                foreach (var line in WrapTextToWidth(font, body, w - pad * 2, textF).Split('\n'))
                {
                    DrawCenteredTextInPanel(sb, font, line, x, cy, w, failed ? ACCENT_ERROR : TEXT_SECONDARY, textF);
                    cy += (int)MeasureText(font, "Ag", textF).Y + Px(2, uiScale);
                }
            }

            // Buttons: [secondary]  [primary]
            int bh = Px(42, uiScale, 32);
            int by = y + h - pad - bh;
            int bw = (w - pad * 3) / 2;
            var left = new Rectangle(x + pad, by, bw, bh);
            var right = new Rectangle(x + pad * 2 + bw, by, bw, bh);
            if (confirming)
            {
                DrawRoomButton(sb, font, pixel, uiScale, "login-no", left, "No, cancel", ACCENT_ERROR);
                DrawRoomButton(sb, font, pixel, uiScale, "login-yes", right, "Yes, that's me", ACCENT_SUCCESS, strong: true);
            }
            else if (waiting)
            {
                DrawRoomButton(sb, font, pixel, uiScale, "login-cancel", left, "Cancel", TEXT_SECONDARY);
                DrawRoomButton(sb, font, pixel, uiScale, "login-reopen", right, "Open the page again", discord,
                    enabled: !string.IsNullOrEmpty(login.LoginUrl));
            }
            else
            {
                DrawRoomButton(sb, font, pixel, uiScale, "login-cancel", left, "Cancel", TEXT_SECONDARY);
                DrawRoomButton(sb, font, pixel, uiScale, "login-continue", right, failed ? "Try again" : "Continue with Discord", discord, strong: true);
            }
        }
    }
}

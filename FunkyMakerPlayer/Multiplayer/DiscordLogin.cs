#nullable enable
using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FunkyMakerPlayer.Multiplayer.Rooms;

namespace FunkyMakerPlayer.Multiplayer;

/// <summary>
/// Logging in with Discord (protocol 5). The game can't receive the OAuth redirect itself, so the
/// online server does the OAuth flow and the game waits for it (server: worker/src/auth.ts):
/// POST /api/auth/start → open the returned URL in the browser → POST /api/auth/poll every 2 s until
/// the player has approved on Discord → session token + account saved in <see cref="MultiplayerSettings"/>,
/// and the open connection says Hello again so it becomes that account.
/// State changes and the result happen on the game thread (via <see cref="NetworkManager.Post"/>).
/// </summary>
public sealed class DiscordLogin
{
    public static DiscordLogin Instance { get; } = new();

    /// <summary>Confirming = Discord answered; the account waits for the player's "is this you?" (nothing saved yet).</summary>
    public enum LoginState { Idle, Starting, Waiting, Confirming, Failed }

    public LoginState State { get; private set; } = LoginState.Idle;
    /// <summary>Shown under the login button: what is happening / what went wrong.</summary>
    public string Message { get; private set; } = "";
    /// <summary>The page opened in the browser (shown so it can be opened by hand if nothing opened).</summary>
    public string LoginUrl { get; private set; } = "";
    public bool Busy => State is LoginState.Starting or LoginState.Waiting or LoginState.Confirming;
    /// <summary>The account Discord logged in as, waiting for <see cref="Confirm"/> / <see cref="Reject"/>.</summary>
    public AccountInfo? PendingAccount { get; private set; }
    private string _pendingToken = "";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private CancellationTokenSource? _cts;

    private DiscordLogin() { }

    private sealed class StartResponse
    {
        public string LoginId { get; set; } = "";
        public string PollKey { get; set; } = "";
        public string Url { get; set; } = "";
        public int ExpiresIn { get; set; } = 600;
        public int Interval { get; set; } = 2;
        public string Error { get; set; } = "";
    }

    private sealed class PollResponse
    {
        public string Status { get; set; } = "";
        public string Error { get; set; } = "";
        public string SessionToken { get; set; } = "";
        public AccountInfo? Account { get; set; }
    }

    /// <summary>Starts a login (opens the browser). Does nothing while one is running.</summary>
    public void Start()
    {
        if (Busy) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        State = LoginState.Starting;
        Message = "Opening Discord...";
        LoginUrl = "";
        string server = NetworkManager.Instance.ServerUrl;
        _ = Task.Run(() => RunAsync(server, cts.Token));
    }

    public void Cancel()
    {
        _cts?.Cancel();
        _cts = null;
        State = LoginState.Idle;
        Message = "";
        LoginUrl = "";
        PendingAccount = null;
        _pendingToken = "";
        ForgetSaved();
    }

    private bool _resumeChecked;

    /// <summary>
    /// Picks up a login saved by an earlier run (Android can close the game while the player is on
    /// Discord's page). Called every frame; only the first call does anything. A login that already got
    /// its answer goes straight back to "is this you?"; one still waiting polls again.
    /// The multiplayer menu opens the login window for it.
    /// </summary>
    public void ResumeSaved()
    {
        if (_resumeChecked) return;
        _resumeChecked = true;
        var settings = MultiplayerSettings.Instance;
        var saved = settings.PendingLogin;
        if (saved == null) return;
        if (settings.IsLoggedIn || saved.Server != NetworkManager.Instance.ServerUrl || string.IsNullOrEmpty(saved.LoginId))
        {
            ForgetSaved();
            return;
        }
        if (saved.Account != null && saved.Token.Length > 0)
        {
            Console.WriteLine("[Discord] Resuming a login that waits for confirmation");
            PendingAccount = saved.Account;
            _pendingToken = saved.Token;
            State = LoginState.Confirming;
            return;
        }
        if (saved.ExpiresUtc <= DateTime.UtcNow)
        {
            ForgetSaved();
            return;
        }
        Console.WriteLine("[Discord] Resuming a login in progress");
        var cts = _cts = new CancellationTokenSource();
        State = LoginState.Waiting;
        LoginUrl = saved.Url;
        Message = "Approve the login on Discord, then come back here.";
        _ = Task.Run(() => PollAsync(saved.Server, saved.LoginId, saved.PollKey, saved.ExpiresUtc,
            TimeSpan.FromSeconds(Math.Clamp(saved.IntervalSeconds, 1, 10)), cts.Token));
    }

    private static void ForgetSaved()
    {
        var settings = MultiplayerSettings.Instance;
        if (settings.PendingLogin == null) return;
        settings.PendingLogin = null;
        settings.Save();
    }

    /// <summary>"Yes, that's me": saves the session and the open connection becomes this account.</summary>
    public void Confirm()
    {
        var account = PendingAccount;
        string token = _pendingToken;
        Cancel();
        if (account == null || token.Length == 0) return;
        var settings = MultiplayerSettings.Instance;
        // A new account has the default colour: keep the one chosen on this device.
        if (account.ColorHue != 180) settings.PlayerColorHue = account.ColorHue;
        settings.ApplyAccount(account, token);
        NetworkManager.Instance.SessionNotice = "";
        if (NetworkManager.Instance.IsConnected) NetworkManager.Instance.ResendProfile();
        Console.WriteLine($"[Discord] Logged in as {account.Username} ({account.PlayerId})");
    }

    /// <summary>"No": forgets what Discord answered; nothing was saved, so this undoes the login.</summary>
    public void Reject() => Cancel();

#if !ANDROID
    /// <summary>Developer harness only (<c>FMP_OPEN=online:loginconfirm</c>): a made-up answer from Discord.</summary>
    internal void DevPending(AccountInfo account)
    {
        PendingAccount = account;
        _pendingToken = "";
        State = LoginState.Confirming;
    }
#endif

    /// <summary>Forgets the account; the connection goes back to being a guest (leaves any room).</summary>
    public void Logout()
    {
        Cancel();
        MultiplayerSettings.Instance.ClearAccount();
        if (NetworkManager.Instance.IsConnected) NetworkManager.Instance.ResendProfile();
    }

    private async Task RunAsync(string server, CancellationToken ct)
    {
        try
        {
            using var startRes = await Http.PostAsync($"{server}/api/auth/start", null, ct).ConfigureAwait(false);
            var start = await startRes.Content.ReadFromJsonAsync<StartResponse>(Json, ct).ConfigureAwait(false);
            if (!startRes.IsSuccessStatusCode || start == null || string.IsNullOrEmpty(start.LoginId))
            {
                Fail(ct, string.IsNullOrEmpty(start?.Error) ? $"The server couldn't start the login ({(int)startRes.StatusCode})." : start!.Error);
                return;
            }

            var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(start.ExpiresIn, 60, 900));
            int intervalSeconds = Math.Clamp(start.Interval, 1, 10);
            var saved = new MultiplayerSettings.PendingDiscordLogin
            {
                Server = server, LoginId = start.LoginId, PollKey = start.PollKey, Url = start.Url,
                ExpiresUtc = deadline, IntervalSeconds = intervalSeconds,
            };
            NetworkManager.Instance.Post(() =>
            {
                if (ct.IsCancellationRequested) return;
                // Saved before the browser opens (same game-thread step): Android may close the game
                // while the player is on Discord's page.
                MultiplayerSettings.Instance.PendingLogin = saved;
                MultiplayerSettings.Instance.Save();
                bool opened = PlatformShare.OpenUrl(start.Url);
                State = LoginState.Waiting;
                LoginUrl = start.Url;
                Message = opened
                    ? "Approve the login on Discord, then come back here."
                    : "Couldn't open the browser. Open the link below to log in.";
            });

            await PollAsync(server, start.LoginId, start.PollKey, deadline, TimeSpan.FromSeconds(intervalSeconds), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[Discord] Login failed: {ex.Message}");
            Fail(ct, "Couldn't reach the server. Check your connection and try again.");
        }
    }

    /// <summary>Asks the server every few seconds whether the player approved on Discord.</summary>
    private async Task PollAsync(string server, string loginId, string pollKey, DateTime deadline, TimeSpan interval, CancellationToken ct)
    {
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
                PollResponse? poll;
                try
                {
                    using var res = await Http.PostAsJsonAsync($"{server}/api/auth/poll", new { loginId, pollKey }, ct).ConfigureAwait(false);
                    poll = await res.Content.ReadFromJsonAsync<PollResponse>(Json, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException) { continue; } // network blip: keep waiting
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { continue; } // request timeout

                if (poll == null || poll.Status == "pending") continue;
                if (poll.Status == "ok" && poll.Account != null && !string.IsNullOrEmpty(poll.SessionToken))
                {
                    var account = poll.Account;
                    string token = poll.SessionToken;
                    // Not saved yet: the player first confirms it's the right account (the login window).
                    NetworkManager.Instance.Post(() =>
                    {
                        if (ct.IsCancellationRequested) return;
                        PendingAccount = account;
                        _pendingToken = token;
                        State = LoginState.Confirming;
                        Message = "";
                        LoginUrl = "";
                        // The server hands the answer out only once: keep it until YES / NO.
                        var settings = MultiplayerSettings.Instance;
                        if (settings.PendingLogin != null)
                        {
                            settings.PendingLogin.Token = token;
                            settings.PendingLogin.Account = account;
                            settings.Save();
                        }
                    });
                    return;
                }
                Fail(ct, string.IsNullOrEmpty(poll.Error) ? "The login failed. Try again." : poll.Error);
                return;
            }
            Fail(ct, "The login took too long. Try again.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[Discord] Login failed: {ex.Message}");
            Fail(ct, "Couldn't reach the server. Check your connection and try again.");
        }
    }

    private void Fail(CancellationToken ct, string message)
    {
        NetworkManager.Instance.Post(() =>
        {
            if (ct.IsCancellationRequested) return;
            State = LoginState.Failed;
            Message = message;
            LoginUrl = "";
            ForgetSaved();
        });
    }
}

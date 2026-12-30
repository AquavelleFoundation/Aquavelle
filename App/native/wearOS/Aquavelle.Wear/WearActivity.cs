// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using Aquavelle.Application.DTOs;

namespace Aquavelle.Wear;

/// <summary>Native read-only product viewport, not a second Avalonia shell or generic
/// continuity engine. No transport is registered in this first source slice.</summary>
[Activity(Label = "@string/app_name", MainLauncher = true, Exported = true, Theme = "@style/AquavelleWearTheme")]
public sealed class WearActivity : Activity
{
    private sealed record Challenge(string PhoneNode, Guid Transfer, Guid Nonce, long Epoch, long Deadline);
    private LinearLayout? _content;
    private Handler? _handler;
    private Java.Lang.Runnable? _tick;
    private readonly List<TextView> _privateText = [];
    private LocalProjectGlance? _held;
    private Challenge? _challenge;
    private long _epoch, _deadline;
    private int _uiThread;
    private bool _active, _focused, _revealed;
    private int _status = Resource.String.transport_not_connected;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state); _uiThread = global::System.Environment.CurrentManagedThreadId;
        Window?.AddFlags(WindowManagerFlags.Secure); // No screenshots/recents snapshot of a revealed private copy.
        _content = new LinearLayout(this) { Orientation = Orientation.Vertical, SaveEnabled = false };
        var width = Resources?.DisplayMetrics?.WidthPixels ?? Dp(200);
        var inset = Resources?.Configuration?.IsScreenRound == true ? (int)Math.Ceiling(width * 0.15) : Dp(12);
        _content.SetPadding(inset, Dp(24), inset, Dp(24));
        var scroll = new ScrollView(this) { FillViewport = true, SaveEnabled = false, Focusable = true };
        scroll.AddView(_content); SetContentView(scroll);
        _handler = new Handler(Looper.MainLooper!);
        _tick = new Java.Lang.Runnable(ObserveExpiry);
        Render();
    }
    protected override void OnResume() { base.OnResume(); _active = true; _focused = false; _epoch++; Forget(Resource.String.transport_not_connected); }
    protected override void OnPause() { _active = false; _focused = false; _epoch++; Forget(Resource.String.copy_cleared); base.OnPause(); }
    protected override void OnDestroy()
    {
        _active = false; _focused = false; _epoch++; Forget(Resource.String.copy_cleared);
        if (_tick is not null) _handler?.RemoveCallbacks(_tick);
        _tick?.Dispose(); _tick = null; _handler?.Dispose(); _handler = null;
        base.OnDestroy();
    }
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus); _focused = hasFocus;
        if (!hasFocus) { _epoch++; Forget(Resource.String.copy_cleared); }
    }
    private bool ForegroundUnlocked => _active && _focused && !IsFinishing && !IsDestroyed
        && GetSystemService(KeyguardService) is KeyguardManager { IsDeviceLocked: false };
    private void RequireUiThread()
    {
        if (global::System.Environment.CurrentManagedThreadId != _uiThread) throw new InvalidOperationException("The native viewport requires its original UI thread.");
    }
    // Only the future native Data Layer adapter may call these, using the ACTUAL
    // authenticated incoming source node. Caller strings alone are never authority.
    // No intent, exported service, deserializer or network listener calls them now.
    internal Guid? BeginReceive(string actualPhoneNode, Guid transfer)
    {
        RequireUiThread();
        if (_challenge is { } previous && SystemClock.ElapsedRealtime() >= previous.Deadline) _challenge = null;
        if (!ForegroundUnlocked || string.IsNullOrWhiteSpace(actualPhoneNode) || transfer == Guid.Empty || _challenge is not null) return null;
        var nonce = Guid.NewGuid();
        _challenge = new(actualPhoneNode, transfer, nonce, _epoch, SystemClock.ElapsedRealtime() + 15_000);
        return nonce;
    }
    internal bool AcceptReceivedCopy(string actualPhoneNode, Guid transfer, Guid nonce, byte[] bytes)
    {
        RequireUiThread(); ArgumentNullException.ThrowIfNull(bytes);
        var challenge = _challenge;
        if (!ForegroundUnlocked || challenge is null || challenge.PhoneNode != actualPhoneNode
            || challenge.Transfer != transfer || challenge.Nonce != nonce || challenge.Epoch != _epoch
            || SystemClock.ElapsedRealtime() >= challenge.Deadline) return false;
        _challenge = null; // A challenged receive is one-use, including malformed/refused data.
        try
        {
            var now = DateTimeOffset.UtcNow;
            var copy = LocalProjectGlance.ReadReceivedCopy(bytes, transfer, nonce, now);
            Forget(Resource.String.copy_hidden); _held = copy; _revealed = false;
            _deadline = SystemClock.ElapsedRealtime() + Math.Min(120_000L, (long)(copy.ExpiresAt - now).TotalMilliseconds);
            Render(); ObserveExpiry();
            // Scheduling/refocus/expiry checks may have cleared the copy. A receipt
            // claims only the exact original copy still held at this boundary.
            return ReferenceEquals(_held, copy) && CopyCurrent;
        }
        catch (InvalidDataException) { return false; } // Preserve an already accepted copy on malformed input.
    }
    private bool CopyCurrent => ForegroundUnlocked && _held is { } copy
        && DateTimeOffset.UtcNow < copy.ExpiresAt && SystemClock.ElapsedRealtime() < _deadline;
    private void Reveal()
    {
        RequireUiThread();
        if (!CopyCurrent) { Forget(Resource.String.copy_expired); return; }
        _revealed = true; _status = Resource.String.copy_read_only; Render();
    }
    private void Forget(int status)
    {
        RequireUiThread();
        if (_tick is not null) _handler?.RemoveCallbacks(_tick);
        _held = null; _challenge = null; _deadline = 0; _revealed = false; _status = status; Render();
    }
    private void ObserveExpiry()
    {
        RequireUiThread();
        if (_tick is not null) _handler?.RemoveCallbacks(_tick);
        if (_held is null) return;
        if (!CopyCurrent) { Forget(Resource.String.copy_expired); return; }
        if (_tick is not null && _handler?.PostDelayed(_tick, 1_000) != true) Forget(Resource.String.copy_cleared);
    }
    private int Dp(int value) => (int)Math.Ceiling(value * (Resources?.DisplayMetrics?.Density ?? 1));
    private void Render()
    {
        if (_content is null) return;
        foreach (var text in _privateText) text.Text = string.Empty;
        _privateText.Clear(); _content.RemoveAllViews();
        AddText(GetString(Resource.String.app_name), false, 22);
        AddText(GetString(_status), false);
        if (_held is not null && !_revealed) AddButton(Resource.String.copy_reveal, Reveal);
        if (_held is { } copy && _revealed)
        {
            AddText(copy.Title, true, 20);
            AddText(GetString(Resource.String.copy_expiry) + " " + copy.ExpiresAt.ToLocalTime().ToString("g"), false);
            foreach (var task in copy.Tasks)
                AddText(GetString(task.Completed ? Resource.String.task_complete : Resource.String.task_open) + ": " + task.Title, true);
            if (copy.Tasks.Count == 0) AddText(GetString(Resource.String.tasks_empty), false);
        }
        if (_held is not null) AddButton(Resource.String.copy_forget, () => Forget(Resource.String.copy_cleared));
        AddButton(Resource.String.about_licenses, ShowLicenses);
    }
    private void AddText(string text, bool isPrivate, int size = 16)
    {
        var view = new TextView(this) { Text = text, TextSize = size, SaveEnabled = false };
        view.SetPadding(0, Dp(4), 0, Dp(8)); _content!.AddView(view);
        if (isPrivate) _privateText.Add(view);
    }
    private void AddButton(int label, Action action)
    {
        var button = new Button(this) { Text = GetString(label), SaveEnabled = false };
        button.SetMinimumHeight(Dp(48)); button.Click += (_, _) => action(); _content!.AddView(button);
    }
    private void ShowLicenses()
    {
        Forget(Resource.String.copy_cleared);
        var assembly = typeof(WearActivity).Assembly;
        var names = assembly.GetManifestResourceNames().Where(name => name.StartsWith("Aquavelle.Wear.Notices.", StringComparison.Ordinal)
            && !name.EndsWith("readiness.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        new AlertDialog.Builder(this)!.SetTitle(Resource.String.about_licenses)!
            .SetItems(names, (_, args) =>
            {
                using var stream = assembly.GetManifestResourceStream(names[args.Which]);
                using var reader = stream is null ? null : new StreamReader(stream);
                new AlertDialog.Builder(this)!.SetTitle(Resource.String.about_licenses)!
                    .SetMessage(reader?.ReadToEnd() ?? GetString(Resource.String.about_missing))!
                    .SetPositiveButton(Android.Resource.String.Ok, (_, _) => { })!.Show();
            })!.Show();
    }
}

using SkinManager.Core;
using SkinManager.Extensions;

namespace SkinManager.Claude;

// API v1 calls ReadState on the WPF dispatcher. Keep UI Automation off that thread.
internal sealed class ConfirmedPage
{
    private static readonly ExtensionState Idle = new(false, null, null, null, null, SkinAppearance.System, 0);
    private readonly object _gate = new();
    private readonly List<(string Digest, ExtensionState State)> _recent = new(5);
    private readonly Func<IntPtr, PageReceipt?> _probe;
    private PageReceipt? _page;
    private ExtensionState _state = Idle;
    private long _observed;
    private int _generation;
    private int _misses;
    private bool _probing;

    internal ConfirmedPage(Func<IntPtr, PageReceipt?> probe) => _probe = probe;

    internal void Observe(PageReceipt receipt, BackgroundSkin? saved)
    {
        if (receipt.Window == 0 || receipt.Phase != "ready" || !PageReceipt.IsDigest(receipt.Digest)) return;
        lock (_gate)
        {
            _generation++;
            Update(receipt, saved is not null && saved.Digest == receipt.Digest
                ? new(true, null, null, saved.Id, saved.Transparency, saved.Mode, saved.Volume) : null);
        }
    }

    internal string Confirm(PageReceipt receipt, Delivery? delivery, string? skinId, double? transparency)
    {
        if (receipt.Window == IntPtr.Zero || receipt.Digest != delivery?.Digest ||
            receipt.Phase != (delivery is null ? "restored" : "ready") || (delivery is not null && skinId is null))
            throw new InvalidOperationException(AppLocalization.IsEnglish
                ? "Claude did not confirm the requested appearance." : "Claude 尚未确认所请求的外观。");

        lock (_gate)
        {
            _generation++;
            Update(receipt, delivery is null ? null :
                new(true, null, null, skinId, transparency, delivery.Mode, delivery.Volume));
            return _state.AppliedRevision!;
        }
    }

    private void Update(PageReceipt receipt, ExtensionState? requested = null)
    {
        _page = receipt;
        _observed = Environment.TickCount64;
        _misses = 0;
        _state = Idle;
        ExtensionState snapshot;
        if (receipt is { Phase: "restored", Digest: null })
            snapshot = Idle with { Connected = true };
        else if (receipt is { Phase: "ready", Digest: { } digest })
        {
            // Track actual use, including clicks inside Claude. Never retain package media here.
            int index = _recent.FindIndex(x => x.Digest == digest);
            if (requested is null && index < 0) return;
            snapshot = requested ?? _recent[index].State;
            if (index >= 0) _recent.RemoveAt(index);
            if (_recent.Count == 5) _recent.RemoveAt(0);
            _recent.Add((digest, snapshot));
        }
        else return;
        var revision = $"{receipt.Session}-{receipt.Sequence}-{receipt.Digest ?? "restored"}";
        _state = snapshot with { Revision = revision, AppliedRevision = revision };
    }

    internal ExtensionState Read()
    {
        lock (_gate)
        {
            if (_page is not { } page) return Idle;
            var age = Environment.TickCount64 - _observed;
            if (!_probing && age >= 700)
            {
                _probing = true;
                var generation = _generation;
                _ = Task.Run(() => Refresh(page, generation));
            }
            // A delayed or stalled probe must not leave a permanent success indication.
            return age < 3500 ? _state : Idle;
        }
    }

    private void Refresh(PageReceipt page, int generation)
    {
        PageReceipt? current;
        try { current = _probe(page.Window); }
        catch { current = null; }
        lock (_gate)
        {
            _probing = false;
            if (_generation != generation) return;
            if (current is null)
            {
                // A route transition may briefly hide the UIA group. Drop the success indication
                // immediately but allow the same page to reappear on the next status check.
                _state = Idle;
                _observed = Environment.TickCount64;
                if (++_misses >= 3) _page = null;
                return;
            }
            if (current.Window != page.Window || current.Session != page.Session || current.Sequence < page.Sequence)
            {
                _page = null;
                _state = Idle;
                return;
            }
            Update(current);
        }
    }

    internal void Invalidate()
    {
        lock (_gate)
        {
            _generation++;
            _page = null;
            _state = Idle;
        }
    }
}

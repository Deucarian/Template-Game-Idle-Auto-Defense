using Deucarian.Persistence;
using System;
using Deucarian.IdleProgression;
using Deucarian.Progression;

namespace Deucarian.TemplateGameIdleAutoDefense
{
    internal interface IIdleAutoDefenseProfileStorage : IDisposable
    {
        string ProfileScopeId { get; }
        string ProfileDocumentName { get; }
        LoadResult<IdleAutoDefensePlayerProfile> LoadProfile();
        bool Save(IdleAutoDefensePlayerProfile profile);
        bool Reset();
    }

    /// <summary>One profile and store lifetime; navigation and presenters never load or dispose storage.</summary>
    internal sealed class IdleAutoDefenseProfileSession : IDisposable
    {
        private readonly IIdleAutoDefenseProfileStorage _store;
        private readonly IIdleAutoDefenseRunSession _run;
        private bool _disposed;
        internal bool CanPersist { get; private set; }
        internal LoadOutcome InitialOutcome { get; private set; }
        internal IdleAutoDefensePlayerProfile Profile { get; private set; }
        internal IdleProgressionResult OfflinePreview { get; set; }
        internal DateTimeOffset OfflinePreviewNowUtc { get; private set; }
        internal string Error { get; private set; } = string.Empty;
        internal string ProfileScopeId => _store.ProfileScopeId;
        internal string ProfileDocumentName => _store.ProfileDocumentName;

        internal IdleAutoDefenseProfileSession(IIdleAutoDefenseProfileStorage store, IIdleAutoDefenseRunSession run)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _run = run ?? throw new ArgumentNullException(nameof(run));
        }

        internal void Initialize()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(IdleAutoDefenseProfileSession));
            if (Profile != null) return;
            var load = _store.LoadProfile();
            InitialOutcome = load.Outcome;
            Profile = load.Document ?? IdleAutoDefensePlayerProfile.CreateDefault();
            // A recovered backup may mask a newer or unreadable primary.
            // It is safe to preview, but never silently overwrite the primary.
            CanPersist = load.Succeeded && load.Document != null &&
                (load.Outcome == LoadOutcome.LoadedPrimary ||
                 load.Outcome == LoadOutcome.Migrated ||
                 load.Outcome == LoadOutcome.CreatedDefault);
            if (!CanPersist)
                Error = load.Outcome == LoadOutcome.RecoveredFromBackup
                    ? "Backup loaded. Saving is paused to protect the original profile."
                    : "Profile unavailable. Saving is paused. Retry loading before resetting progress.";
            if (Profile.Progression != null && Profile.Progression.HasData && !_run.RestorePersistentProgression(Profile.Progression))
            {
                CanPersist = false;
                Error = "Persistent progression could not be restored. Saving is paused.";
            }
        }

        internal void Persist(DateTimeOffset nowUtc)
        {
            if (_disposed || !CanPersist || Profile == null) return;
            Profile.LastSeenUtcTicks = nowUtc.UtcTicks;
            Profile.Progression = _run.CapturePersistentProgression();
            if (!_store.Save(Profile))
            {
                CanPersist = false;
                Error = "Progress could not be saved. Saving is paused. Check storage and reload.";
            }
        }

        internal bool Reset()
        {
            if (_disposed) return false;
            CanPersist = false;
            if (!_store.Reset())
            {
                Error = "Reset failed. Saving is paused. Check storage and retry.";
                return false;
            }
            Profile = IdleAutoDefensePlayerProfile.CreateDefault();
            OfflinePreview = null;
            Error = string.Empty;
            CanPersist = true;
            return true;
        }

        internal void PrepareOfflinePreview(DateTimeOffset nowUtc)
        {
            OfflinePreviewNowUtc = nowUtc;
            var settings = _run.Snapshot.ActiveOfflineProgression;
            if (settings == null || !settings.Enabled)
            {
                OfflinePreview = null;
                return;
            }
            DateTimeOffset lastClaim = SafeUtc(Math.Max(Profile.LastSeenUtcTicks, Profile.LastOfflineClaimUtcTicks), nowUtc);
            OfflinePreview = settings.Calculate(lastClaim, nowUtc);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _store.Dispose();
        }

        internal static DateTimeOffset SafeUtc(long ticks, DateTimeOffset fallback)
        {
            if (ticks <= DateTimeOffset.MinValue.UtcTicks || ticks >= DateTimeOffset.MaxValue.UtcTicks) return fallback;
            try { return new DateTimeOffset(ticks, TimeSpan.Zero); }
            catch (ArgumentOutOfRangeException) { return fallback; }
        }

        internal static long GetRewardAmount(IdleProgressionResult result, string currencyId)
        {
            if (result == null || string.IsNullOrWhiteSpace(currencyId)) return 0L;
            for (int i = 0; i < result.Reward.CurrencyLines.Count; i++)
            {
                CurrencyLine line = result.Reward.CurrencyLines[i];
                if (string.Equals(line.CurrencyId.Value, currencyId, StringComparison.OrdinalIgnoreCase)) return line.Amount.Value;
            }
            return 0L;
        }
    }
}

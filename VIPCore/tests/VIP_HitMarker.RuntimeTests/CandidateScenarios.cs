using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VIP_HitMarker;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

internal static partial class Program
{
    static partial void AddCandidateTests(List<Action> tests) => tests.AddRange(new Action[]
    {
        BootstrapWithoutCoreAndAfterUnload,
        RegistrationRollbackAndReload,
        FirstSnapshotIsFilteredDuringSpawn,
        IdleListenersDetachOutsideDispatch,
        NewActivationCancelsPendingDetach,
        MapEndClearsAndOldDetachCannotWin,
        RetiringParticlesAreDeniedUntilGone,
        BroadcastMasksDenyActiveAndRetiringMarkers,
        OwnerAndObserverIdentityCannotBeInherited,
        PawnAndParticleSerialReuse,
        HighSlotsAndUnsupportedRecipients,
        FailedCreateAndSpawnDoNotLeak,
        ReentrantCleanupDoesNotRemoveTwice,
        ReentrantHitDoesNotPublishTwoMarkers,
        ReentrantRoundEndAbortsReplacement,
        UnloadContinuesAfterOneDestroyFailure,
        HotPathSkipsConfigurationForRejectedHits,
        RepeatedHitsAndPreviewsDoNotRetainTimers,
        TwentyFourOwnersKeepIndependentSnapshots,
        MalformedEntriesDoNotDiscardValidParticles,
        StaleMenuCannotWriteOrPreview
    });

    private static void BootstrapWithoutCoreAndAfterUnload()
    {
        var f = new Fixture(start: false);
        f.Plugin.Load(hotReload: false);
        f.Plugin.OnAllPluginsLoaded(hotReload: false);
        Server.RunWorldUpdate();
        Equal(0, f.Core.Registrations);
        Equal(0, Server.PendingWorldUpdates, "Missing provider must not cause polling");
        Equal(1, f.Plugin.ListenerCount<Listeners.OnServerPrecacheResources>());

        f = new Fixture(start: false);
        f.Plugin.Load(hotReload: true);
        f.Plugin.Unload(hotReload: true);
        PluginCapability<IVipCoreApi>.Provider = () => f.Core;
        Server.RunWorldUpdate();
        f.Plugin.OnAllPluginsLoaded(hotReload: true);
        Equal(0, f.Core.Registrations, "Already queued bootstrap must not revive an unloaded instance");
        Equal(0, f.Core.SubscriberCount);
        Equal(0, f.Plugin.ListenerCount());
        Equal(0, f.Plugin.EventCount);

        f = new Fixture(start: false);
        f.Plugin.Load(hotReload: true);
        f.Plugin.OnAllPluginsLoaded(hotReload: true);
        PluginCapability<IVipCoreApi>.Provider = () => f.Core;
        Server.RunWorldUpdate();
        f.Core.Ready();
        Equal(1, f.Core.Registrations, "Provider becoming available on the queued world update registers once");
        f.Hit();
        Equal(Body, f.Last.EffectName);
    }

    private static void RegistrationRollbackAndReload()
    {
        var f = new Fixture(start: false);
        f.Core.FailRegistration = true;
        PluginCapability<IVipCoreApi>.Provider = () => f.Core;
        f.Plugin.Load(hotReload: false);
        try { f.Plugin.OnAllPluginsLoaded(hotReload: false); }
        catch (InvalidOperationException e) when (e.Message == "Injected partial Core registration failure") { }
        Equal(1, f.Core.Registrations);
        Equal(1, f.Core.Unregistrations);
        Check(f.Core.Feature == null, "Partially registered Core feature must be rolled back");
        Equal(0, f.Core.SubscriberCount);
        Equal(0, f.Plugin.EventCount);
        Equal(0, f.Plugin.ListenerCount<Listeners.OnTick>());
        Equal(0, f.Plugin.ListenerCount<Listeners.CheckTransmit>());
        f.Plugin.Unload(hotReload: false);
        DrainWorld();

        f.Core.FailRegistration = false;
        var reload = new VipHitMarker();
        reload.Load(hotReload: true);
        Server.RunWorldUpdate();
        reload.OnAllPluginsLoaded(hotReload: true);
        f.Core.Ready();
        Equal(2, f.Core.Registrations);
        Equal<HookResult?>(HookResult.Continue, reload.Fire(new EventPlayerHurt(f.Shooter, f.Victim)));
        Equal(Body, f.Last.EffectName);
        reload.Unload(hotReload: true);
        DrainWorld();
        Equal(2, f.Core.Unregistrations);
        Equal(0, reload.ListenerCount());
        Equal(0, reload.EventCount);
        Equal(0, f.Core.SubscriberCount);
    }

    private static void FirstSnapshotIsFilteredDuringSpawn()
    {
        var f = new Fixture();
        var observer = f.Player(4, alive: false);
        Observe(observer, f.Shooter);
        var snapshots = 0;
        void AtNativeCall(CParticleSystem particle)
        {
            var index = (int)particle.Index;
            var rows = f.Transmit((observer, true), (f.Victim, true), (f.Shooter, true));
            Equal(false, rows[1].Contains(index), "Never transmit to an outsider, even during native spawn");
            snapshots++;
        }
        Utilities.OnSpawn = Utilities.OnStart = AtNativeCall;
        f.Hit();
        f.Hit();
        Equal(4, snapshots);
        var final = f.Transmit((observer, true), (f.Victim, true), (f.Shooter, true));
        var index = (int)f.Last.Index;
        Check(final[0].Contains(index) && final[2].Contains(index), "Completed marker is visible immediately to its intended recipients");
        Check(!final[1].Contains(index), "Outsider remains denied after successful Start");
        Equal(0, Server.PendingWorldUpdates, "Replacement needs no idle-detach action");
        Equal(1, f.Plugin.ListenerCount<Listeners.OnTick>());
        Equal(1, f.Plugin.ListenerCount<Listeners.CheckTransmit>());
    }

    private static void IdleListenersDetachOutsideDispatch()
    {
        var f = new Fixture();
        AssertIdle(f);
        f.Hit();
        var afterModule = 0;
        Listeners.OnTick tail = () => afterModule++;
        f.Plugin.RegisterListener(tail);
        f.Step(1);
        Check(!f.Last.IsValid, "Marker has expired");
        Equal(1, afterModule, "Next tick listener still got its call after expiration");
        QueueAfterRetiring(f);
        DrainWorld();
        Equal(1, f.Plugin.ListenerCount<Listeners.OnTick>(), "Only the other listener remains");
        Equal(0, f.Plugin.ListenerCount<Listeners.CheckTransmit>());
        var before = afterModule;
        f.Step(2);
        Equal(before + 1, afterModule);
        f.Plugin.RemoveListener(tail);
        AssertIdle(f);
    }

    private static void NewActivationCancelsPendingDetach()
    {
        var f = new Fixture();
        f.Hit();
        f.Step(1);
        QueueAfterRetiring(f);
        f.Hit();
        DrainWorld();
        Check(f.Last.IsValid, "Still live after stale detach callback");
        Equal(1, f.Plugin.ListenerCount<Listeners.OnTick>());
        Equal(1, f.Plugin.ListenerCount<Listeners.CheckTransmit>());
        f.Step(1.125);
        Equal(2, f.Last.Poses.Count);
        f.Step(1.5);
        AssertSettledIdle(f);
    }

    private static void MapEndClearsAndOldDetachCannotWin()
    {
        var f = new Fixture();
        f.Hit();
        var old = f.Last;
        f.Plugin.Invoke<Listeners.OnMapEnd>(callback => callback());
        Check(!old.IsValid, "Map end removes active marker");
        var attempts = Utilities.CreateAttempts;
        f.Hit();
        Equal(attempts, Utilities.CreateAttempts, "Don't show new markers in a stopping world");
        f.Plugin.StopMapTimers();
        Utilities.NextParticleIndex = old.Index;
        Server.TickedTime = 0;
        f.Plugin.Invoke<Listeners.OnMapStart>(callback => callback("new-map"));
        f.Hit();
        var current = f.Last;
        Equal(old.Index, current.Index);
        Check(old.EntityHandle.Raw != current.EntityHandle.Raw, "Test must recycle an index with a new serial");
        DrainWorld();
        Check(current.IsValid, "Prior world detach cannot touch current particle");
        Equal(1, f.Plugin.ListenerCount<Listeners.OnTick>());
        Equal(1, f.Plugin.ListenerCount<Listeners.CheckTransmit>());
        f.Step(.125);
        Equal(2, current.Poses.Count);
        Equal(0, f.Core.CookieWrites);
        f.Step(1);
        AssertSettledIdle(f);
    }

    private static void RetiringParticlesAreDeniedUntilGone()
    {
        var f = new Fixture();
        Utilities.DeferRemove = true;
        f.Hit();
        var retiring = f.Last;
        var oldIndex = (int)retiring.Index;
        var duringDestroy = false;
        Utilities.OnDestroy = particle =>
        {
            if (!ReferenceEquals(particle, retiring)) return;
            duringDestroy = true;
            Check(f.Transmit((f.Shooter, true), (null, true)).All(row => !row.Contains(oldIndex)),
                "Remove is reentrant: both previously authorized owners and unknown viewers must be denied during Destroy");
        };
        f.Hit();
        Check(duringDestroy && retiring.IsValid, "Test must exercise a native-model particle still valid after Remove");
        var replacement = f.Last;
        var rows = f.Transmit((f.Shooter, true), (f.Victim, true));
        Check(rows.All(row => !row.Contains(oldIndex)), "Retiring entity is deny-all while still resolvable");
        Equal(true, rows[0].Contains((int)replacement.Index));
        Equal(false, rows[1].Contains((int)replacement.Index));
        retiring.Invalidate();
        _ = new CBaseEntity { EntityHandle = new(Utilities.Raw(retiring.Index)), DesignerName = "prop_dynamic" };
        Check(f.Transmit((f.Victim, true))[0].Contains(oldIndex), "Retiring record with recycled index must not suppress an unrelated entity");
        f.Step(1);
        Check(replacement.IsValid, "Second defer must leave the replacement resolvable");
        Check(!f.Transmit((f.Shooter, true))[0].Contains((int)replacement.Index), "Deferred expiration keeps filter armed");
        replacement.Invalidate();
        f.Step(2);
        AssertSettledIdle(f);
        Equal(1, retiring.Calls.Count(call => call == "Remove"));
        Equal(1, replacement.Calls.Count(call => call == "Remove"));
    }

    private static void BroadcastMasksDenyActiveAndRetiringMarkers()
    {
        var f = new Fixture();
        Utilities.DeferRemove = true;
        f.Hit();
        var retiring = (int)f.Last.Index;
        f.Hit();
        var active = (int)f.Last.Index;
        var forced = new HashSet<int> { active, retiring, UnrelatedIndex };
        var storage = System.Runtime.InteropServices.GCHandle.Alloc(forced);
        try
        {
            var broadcast = new CCheckTransmitInfo { TransmitAlways = new((nint)storage) };
            broadcast.TransmitEntities.UnionWith(forced);
            // No controller on the broadcast row; the second row has no forced mask or PVS bit.
            var ordinary = new CCheckTransmitInfo();
            f.Plugin.Invoke<Listeners.CheckTransmit>(cb => cb(new((broadcast, null), (ordinary, f.Shooter))));
            Check(forced.SetEquals(new[] { UnrelatedIndex }), "HLTV/Replay forced bits must not bypass denial");
            Check(broadcast.TransmitEntities.SetEquals(forced), "Filter both broadcast masks");
            Equal(0, ordinary.TransmitEntities.Count, "Never force delivery to the shooter outside PVS");
        }
        finally { storage.Free(); }
    }

    private static void OwnerAndObserverIdentityCannotBeInherited()
    {
        var f = new Fixture();
        var observer = f.Player(4, alive: false);
        Observe(observer, f.Shooter);
        f.Hit();
        var particle = f.Last;
        var index = (int)particle.Index;
        Check(f.Transmit((observer, true))[0].Contains(index), "Initially approved observer sees the marker");
        observer.PawnIsAlive = true;
        Check(!f.Transmit((observer, true))[0].Contains(index), "An approved observer that respawns is denied");
        observer.PawnIsAlive = false;
        Observe(observer, f.Victim);
        Check(!f.Transmit((observer, true))[0].Contains(index), "An approved observer who switched targets is denied");
        f.Disconnect(observer);
        var replacement = f.Player(4, alive: false, steamId: observer.SteamID);
        f.Plugin.Invoke<Listeners.OnClientPutInServer>(callback => callback(replacement.Slot));
        Observe(replacement, f.Shooter);
        Check(!f.Transmit((replacement, true))[0].Contains(index), "Slot/SteamID reuse cannot inherit prior view permission");
        f.Hit();
        index = (int)f.Last.Index;
        Check(f.Transmit((replacement, true))[0].Contains(index), "Reconnected spectator is eligible for a new marker");

        // Replace the controller without sending callbacks to exercise raw identity checking itself.
        var newOwner = f.Player(f.Shooter.Slot, steamId: f.Shooter.SteamID);
        Check(!f.Transmit((newOwner, true))[0].Contains(index), "A different controller serial cannot inherit ownership");
        f.Step(.125);
        Check(!f.Last.IsValid, "An invalid owner cannot keep a live marker following");
        AssertSettledIdle(f);
    }

    private static void PawnAndParticleSerialReuse()
    {
        var f = new Fixture();
        var observer = f.Player(4, alive: false);
        Observe(observer, f.Shooter);
        f.Hit();
        var particle = f.Last;
        var oldPawn = f.Shooter.PlayerPawn.Value!;
        var newPawn = Fixture.NewPawn(f.Shooter.Slot);
        f.Shooter.PlayerPawn = new(newPawn.EntityHandle.Raw);
        Observe(observer, f.Shooter);
        Equal(oldPawn.Index, newPawn.Index);
        Check(oldPawn.EntityHandle.Raw != newPawn.EntityHandle.Raw, "Test must change pawn serial");
        Check(!f.Transmit((observer, true))[0].Contains((int)particle.Index), "Same-index replacement pawn isn't the observed target");
        f.Step(.125);
        Check(!particle.IsValid, "Don't follow a different pawn after respawn");
        Equal(1, particle.Poses.Count);
        f.Hit();
        particle = f.Last;
        particle.Invalidate();
        var replacement = new CBaseEntity { EntityHandle = new(Utilities.Raw(particle.Index)), DesignerName = "prop_dynamic" };
        Check(f.Transmit((f.Victim, true))[0].Contains((int)replacement.Index), "Do not clear a recycled index before next Tick");
        f.Step(.25);
        Check(replacement.IsValid, "Teardown must not remove another entity of the same index");
        Sequence(particle.Calls, "Teleport", "Spawn", "Start");
        AssertSettledIdle(f);
    }

    private static void HighSlotsAndUnsupportedRecipients()
    {
        var f = new Fixture();
        var shooter64 = f.Player(64);
        var observer63 = f.Player(63, alive: false);
        var observer69 = f.Player(69, alive: false);
        var observer127 = f.Player(127, alive: false);
        var collidingZero = f.Player(0);
        var unsupported128 = f.Player(128, alive: false);
        var unsupportedNegative = f.Player(-1, alive: false);
        var invalid = f.Player(3, alive: false);
        invalid.Invalidate();
        foreach (var observer in new[] { observer63, observer69, observer127, unsupported128, unsupportedNegative })
            Observe(observer, shooter64);
        f.SeedVip(shooter64);
        f.Hit(shooter64);
        var index = (int)f.Last.Index;
        var rows = f.Transmit((unsupportedNegative, true), (observer127, true), (shooter64, true), (invalid, true),
            (observer69, true), (null, true), (observer63, true), (unsupported128, true), (collidingZero, true));
        var expected = new[] { false, true, true, false, true, false, true, false, false };
        for (var i = 0; i < rows.Length; i++) Equal(expected[i], rows[i].Contains(index), $"Snapshot row {i}");
        f.SeedVip(unsupported128);
        f.Hit(unsupported128);
        Equal(1, Utilities.CreateAttempts, "Unsupported owner slot rejected before native creation");
    }

    private static void FailedCreateAndSpawnDoNotLeak()
    {
        var f = new Fixture();
        Utilities.FailCreate = true;
        f.Hit();
        AssertSettledIdle(f);
        Utilities.FailCreate = false;
        Utilities.OnSpawn = particle => particle.Invalidate();
        f.Hit();
        Sequence(f.Last.Calls, "Teleport", "Spawn");
        AssertSettledIdle(f);

        Utilities.OnSpawn = _ => throw new InvalidOperationException("Injected native spawn failure");
        try { f.Hit(); }
        catch (InvalidOperationException e) when (e.Message == "Injected native spawn failure") { }
        Check(!f.Last.IsValid, "Spawn exceptions must clean up the entity already created");
        Equal(1, f.Last.Calls.Count(call => call == "Remove"));
        Equal(0, f.Last.Calls.Count(call => call == "Start"));
        AssertSettledIdle(f);
    }

    private static void ReentrantCleanupDoesNotRemoveTwice()
    {
        var f = new Fixture();
        f.Hit();
        Utilities.OnDestroy = _ => f.Plugin.Fire(new EventRoundEnd());
        f.Plugin.Fire(new EventRoundEnd());
        Sequence(f.Last.Calls, "Teleport", "Spawn", "Start", "DestroyImmediately", "Remove");
        AssertSettledIdle(f);
    }

    private static void ReentrantHitDoesNotPublishTwoMarkers()
    {
        var f = new Fixture();
        f.Hit();
        var first = f.Last;
        var reentered = false;
        Utilities.OnDestroy = particle =>
        {
            if (!ReferenceEquals(particle, first) || reentered) return;
            reentered = true;
            f.Hit(headshot: true);
        };
        f.Hit();
        Check(reentered, "The nested Hit must run before the outer Show completes");
        Check(!first.IsValid, "The preceding particle was retired");
        Equal(2, Utilities.CreateAttempts, "Only one replacement may be created for the slot");
        Equal(1, Utilities.Particles.Count(particle => particle.IsValid));
        f.Step(1);
        AssertSettledIdle(f);
    }

    private static void ReentrantRoundEndAbortsReplacement()
    {
        var f = new Fixture();
        f.Hit();
        Utilities.OnDestroy = _ => f.Plugin.Fire(new EventRoundEnd());
        f.Hit();
        Equal(1, Utilities.CreateAttempts, "Round end from native Destroy must invalidate outer replacement work");
        AssertSettledIdle(f);
        Utilities.OnDestroy = null;
        f.Hit();
        Check(f.Last.IsValid, "Round end must not permanently suppress hits");
    }

    private static void UnloadContinuesAfterOneDestroyFailure()
    {
        var f = new Fixture();
        var other = f.Player(10);
        f.SeedVip(other);
        f.Hit();
        var failing = f.Last;
        f.Hit(other);
        var clean = f.Last;
        Utilities.OnDestroy = particle =>
        {
            if (ReferenceEquals(particle, failing)) throw new InvalidOperationException("Injected native destroy failure");
        };
        try { f.Plugin.Unload(hotReload: true); }
        catch (InvalidOperationException e) when (e.Message == "Injected native destroy failure") { }
        Check(!clean.IsValid, "A failure in one owner's teardown cannot skip another owner");
        Check(!failing.IsValid, "Remove should still be attempted if DestroyImmediately throws");
        Equal(0, f.Core.SubscriberCount);
        Equal(0, f.Plugin.ListenerCount());
        Equal(0, f.Plugin.EventCount);
        AssertSettledIdle(f);
    }

    private static void HotPathSkipsConfigurationForRejectedHits()
    {
        foreach (var off in new[] { null, """{"m":"off"}""" })
        {
            var f = new Fixture(cookie: off);
            for (var i = 0; i < 128; i++) f.Hit();
            Equal(1, f.Core.CookieReads, "Warm default-off and explicit-off reuse parsed preferences");
            Equal(0, f.Core.ValueReads, "Default/off hits must not read group configuration");
            Equal(0, Utilities.PlayerWalks);
            Equal(0, Utilities.CreateAttempts);
            Equal(0, f.Core.CookieWrites);
            AssertIdle(f);
        }

        var selected = new Fixture();
        selected.Victim.Team = selected.Shooter.Team;
        selected.Hit();
        Equal(0, selected.Core.ValueReads, "Friendly hit rejects before group read");
        ConVarFfa(true);
        selected.Hit();
        Equal(Body, selected.Last.EffectName);
        var reads = selected.Core.ValueReads;
        selected.Core.States[selected.Shooter.SteamID] = FeatureState.Disabled;
        selected.Hit();
        Equal(reads, selected.Core.ValueReads, "Access must be revalidated even with warm selected preferences");
        Equal(1, Utilities.CreateAttempts);
    }

    private static void ConVarFfa(bool value) => CounterStrikeSharp.API.Modules.Cvars.ConVar.Ffa.Value = value;

    private static void RepeatedHitsAndPreviewsDoNotRetainTimers()
    {
        const int passes = 256;
        var f = new Fixture();
        f.OpenMenu();
        for (var i = 0; i < passes; i++)
        {
            f.Hit();
            f.Click("hitmarker.Preview");
        }
        Equal(2 * passes, Utilities.CreateAttempts);
        Equal(1, Utilities.Particles.Count(particle => particle.IsValid));
        Equal(0, f.Plugin.Timers.Count);
        Equal(0, Server.PendingWorldUpdates, "Repeated replacements should not enqueue detach every time");
        f.Step(1);
        AssertSettledIdle(f);
        Check(Utilities.Particles.All(particle => particle.Calls.Count(call => call == "Remove") == 1), "Each replaced or expired particle is removed once");
    }

    private static void TwentyFourOwnersKeepIndependentSnapshots()
    {
        var f = new Fixture();
        var controllers = Enumerable.Range(10, 24).Select(slot => f.Player(slot)).ToArray();
        foreach (var controller in controllers)
        {
            f.SeedVip(controller, """{"m":"first","sp":false}""");
            f.Hit(controller);
        }
        Equal(0, Utilities.PlayerWalks, "No roster enumeration when spectators are disabled");
        Equal(24, Utilities.Particles.Count);
        Equal(1, f.Plugin.ListenerCount<Listeners.OnTick>());
        Equal(1, f.Plugin.ListenerCount<Listeners.CheckTransmit>());
        var reordered = controllers.Reverse().Select(controller => ((CCSPlayerController?)controller, true)).ToArray();
        var rows = f.Transmit(reordered);
        for (var i = 0; i < rows.Length; i++)
        {
            var ownIndex = (int)Utilities.Particles[rows.Length - 1 - i].Index;
            Check(rows[i].SetEquals(new[] { UnrelatedIndex, ownIndex }), "Each reordered recipient must receive exactly their own particle");
        }
        f.Step(.125);
        Check(Utilities.Particles.All(particle => particle.Poses.Count == 2), "Each of 24 markers follows once per frame");
        f.Step(.375);
        AssertSettledIdle(f);
    }

    private static void MalformedEntriesDoNotDiscardValidParticles()
    {
        CheckManifest("""
            { "Groups": {
              "broken": false,
              "badValues": { "Values": 7 },
              "vip": { "Values": { "HitMarker": [
                false, null, { "particle": 42, "headshot": [] },
                { "particle": "particles/body.vpcf", "headshot": null },
                { "particle": "PARTICLES/BODY.vpcf", "headshot": "particles/head.vpcf" },
              ] } },
              "gold": { "Values": { "HitMarker": [{ "particle": "particles/alternate.vpcf" }] } },
            } }
            """);
        var f = new Fixture();
        f.Core.Entries["vip"] = Entries(null!, Entry("broken", null!), Entry("first", Body, headshot: null));
        f.Hit(headshot: true);
        Equal(Body, f.Last.EffectName, "Null optional headshot falls back to standard particle despite malformed siblings");
    }

    private static void StaleMenuCannotWriteOrPreview()
    {
        var f = new Fixture();
        f.OpenMenu();
        var stale = f.Menu;
        f.Core.States[f.Shooter.SteamID] = FeatureState.Disabled;
        stale.Click(f.Shooter, "hitmarker.Duration");
        Equal(0, f.Core.CookieWrites);
        Equal(0, Utilities.CreateAttempts);
        f.Core.States[f.Shooter.SteamID] = FeatureState.Enabled;
        f.OpenMenu();
        stale = f.Menu;
        f.Plugin.Unload(hotReload: true);
        stale.Click(f.Shooter, "hitmarker.Preview");
        stale.Click(f.Shooter, "hitmarker.Duration");
        Equal(0, f.Core.CookieWrites);
        Equal(0, Utilities.CreateAttempts);
        Equal(0, f.Core.SubscriberCount);
        AssertSettledIdle(f);
    }

    private static void DrainWorld()
    {
        for (var i = 0; i < 8 && Server.PendingWorldUpdates > 0; i++) Server.RunWorldUpdate();
        Equal(0, Server.PendingWorldUpdates, "World update queue never became idle");
    }

    private static void QueueAfterRetiring(Fixture f)
    {
        if (Server.PendingWorldUpdates == 0) f.Step(Server.TickedTime + 1.0 / 64);
        Equal(1, Server.PendingWorldUpdates, "Detach is coalesced into one pending world update");
    }

    private static void AssertSettledIdle(Fixture f)
    {
        // A removed wrapper may need a subsequent tick to prove it is no longer resolvable.
        f.Step(Server.TickedTime + 1.0 / 64);
        DrainWorld();
        AssertIdle(f);
    }

    private static void AssertIdle(Fixture f)
    {
        Equal(0, f.Plugin.ListenerCount<Listeners.OnTick>());
        Equal(0, f.Plugin.ListenerCount<Listeners.CheckTransmit>());
        Equal(0, f.Plugin.Timers.Count);
        Equal(0, Utilities.Particles.Count(particle => particle.IsValid));
    }
}

using System;
using System.Collections;
using System.IO;
using System.Linq;
using DotAgeCoop.Hooks;
using DotAgeCoop.Lobby;
using DotAgeCoop.Net;
using DotAgeCoop.Sync;
using DotAgeCoop.UI;
using MelonLoader;
using Steamworks;
using UnityEngine;
using static DotAgeCoop.Net.CoopMessageType;

partial class Program
{
    static int passed;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        passed++;
    }

    readonly SteamLobbyService steam = new();
    readonly MelonLogger.Instance log = new();
    readonly CoopSession session;
    readonly DialogueSyncService dialogue;
    readonly TurnSyncService turn;
    readonly LoadSyncService load;
    Game game => Game.I;

    Program(bool host)
    {
        MelonCoroutines.Running.Clear();
        Game.Ready = false;
        Game.I = new Game();
        game.passTurnController = game.startGameController = game;
        SteamUser.Id = host ? 1UL : 2UL;
        steam.IsHost = host;
        session = new CoopSession(steam, new LocalLobbyService(log), log);
        dialogue = new DialogueSyncService(session, log);
        turn = new TurnSyncService(session, log);
        load = new LoadSyncService(session, log);
        steam.LobbyChanged();
    }

    void Receive(CoopMessageType type, byte[] data, ulong from = 0)
    {
        if (from == 0) from = steam.IsHost ? 2UL : 1UL;
        steam.Inbox.Enqueue((new CSteamID(from), CoopProtocol.Pack(type, data)));
        session.Tick();
    }

    void Receive(CoopMessageType type, string key) => Receive(type, CoopProtocol.StringPayload(key));
    int Sent(CoopMessageType type) => steam.Sent.Count(p => p.Type == type);

    TutorialInstance Show(string key)
    {
        var box = new TutorialInstance { key = key };
        game.tutorialController.CurrentTutorialInstance = box;
        dialogue.OnDialogueShown(box);
        return box;
    }

    void HostDialogue()
    {
        var tutorial = Show("tutorial_intro_start");
        Check(dialogue.ShouldAllowComplete(tutorial, false), "host tutorial stays local");
        Receive(DialogueReady, "tutorial_research_bar");
        Check(steam.Sent.Single().Target == 2 && Sent(DialogueAdvance) == 1 && tutorial.clicked == 0,
              "stock guest tutorial click receives a private acknowledgement");

        Receive(DialogueReady, "intro");
        Receive(DialogueReady, "intro");
        var box = Show("intro");
        Check(dialogue.ReadyCount == 1, "early guest click survives show and duplicates count once");
        box.AfterComplete = () => Show("intro2");
        dialogue.ShouldAllowComplete(box, false);
        Check(box.clicked == 1 && Sent(DialogueAdvance) == 2, "guest-first advances once");
        var next = game.tutorialController.CurrentTutorialInstance;
        dialogue.ShouldAllowComplete(next, false);
        Receive(DialogueReady, "intro");
        Check(dialogue.ReadyCount == 1 && next.clicked == 0, "late vote cannot complete a similar key");
        Receive(DialogueReady, "intro2");
        Check(next.clicked == 1, "host-first after a synchronous box change");
        var waiting = Show("host_only");
        dialogue.ShouldAllowComplete(waiting, false);
        Time.unscaledTime += 40;
        dialogue.Tick();
        Check(dialogue.ShowWaitingPrompt && waiting.clicked == 0, "slow reader is never auto-skipped");
        int before = Sent(DialogueAdvance);
        Receive(DialoguePresence, CoopProtocol.PackDialogueReadyStatus(waiting.key, 1, 1));
        Time.unscaledTime += 8;
        dialogue.Tick();
        Check(waiting.clicked == 0 && Sent(DialoguePresence) >= 2, "slow reader presence keeps a shared box open");
        Receive(DialoguePresence, CoopProtocol.PackDialogueReadyStatus(waiting.key, 0, 1));
        Time.unscaledTime += 6;
        dialogue.Tick();
        Receive(DialoguePresence, CoopProtocol.PackDialogueReadyStatus(waiting.key, 0, 1));
        Check(waiting.clicked == 1 && Sent(DialogueAdvance) == before, "confirmed host-only click finishes automatically");
        var unread = Show("unread");
        Receive(DialogueReady, "guest_only");
        Time.unscaledTime += 1;
        dialogue.Tick();
        Time.unscaledTime += 6;
        dialogue.Tick();
        Check(unread.clicked == 0 && steam.Sent.Last().Target == 2 &&
              CoopProtocol.ReadString(steam.Sent.Last().Data) == "guest_only",
              "automatic guest-only acknowledgement leaves an unread host box alone");
        dialogue.ShouldAllowComplete(unread, false);
        steam.Members.Remove(2);
        steam.PeerLeft(new CSteamID(2));
        Check(!dialogue.ShowWaitingPrompt && dialogue.ShouldAllowComplete(unread, false),
              "departure permits solo continuation");
    }

    void GuestDialogue()
    {
        steam.LobbyChanged();
        steam.LobbyChanged();
        Check(Sent(HostGameRequest) == 1, "membership callbacks do not trigger a second join");
        var box = Show("intro1");
        dialogue.ShouldAllowComplete(box, false);
        Receive(DialogueReadyStatus, CoopProtocol.PackDialogueReadyStatus("intro", 1, 2));
        Time.unscaledTime += 3;
        dialogue.Tick();
        Check(Sent(DialogueReady) == 2 && CoopProtocol.ReadString(steam.Sent.Last().Data) == box.key,
              "status for another box cannot redirect retries");
        Receive(DialogueAdvance, "intro");
        steam.Members.Add(3);
        Receive(DialogueAdvance, CoopProtocol.StringPayload(box.key), 3);
        Check(box.clicked == 0, "ignore prefix matches and non-host advances");
        FocusGroupStatics.CurrentlyFocused = new FocusGroupStatics { IgnoreSpecialFocus = true };
        Receive(DialogueAdvance, box.key);
        Check(box.clicked == 0, "focus has not accepted the completion yet");
        Time.unscaledTime += 10;
        dialogue.Tick();
        FocusGroupStatics.CurrentlyFocused = null;
        dialogue.Tick();
        Receive(DialogueAdvance, box.key);
        Check(box.clicked == 1, "retry after focus clears and ignore duplicate advance");

        Receive(DialoguePresence, box.key);
        Check(steam.Sent.Last().Type == DialoguePresence &&
              CoopProtocol.TryReadDialogueReadyStatus(steam.Sent.Last().Data, out var report) &&
              report.ReadyCount == 1, "guest reports a visible step");
        Receive(DialoguePresence, "different");
        Check(CoopProtocol.TryReadDialogueReadyStatus(steam.Sent.Last().Data, out report) &&
              report.ReadyCount == 0, "guest reports a different step");
        GameBootstrapService.BlocksPlayInput = true;
        Receive(DialoguePresence, "different");
        Check(CoopProtocol.TryReadDialogueReadyStatus(steam.Sent.Last().Data, out report) &&
              report.ReadyCount == 1, "loading is not evidence of a missing step");
        bool result = true;
        Check(LobbyInputBlockPatches.GetMouseButtonDownPrefix(0, ref result) &&
              LobbyInputBlockPatches.GetMouseButtonPrefix(0, ref result) &&
              LobbyInputBlockPatches.GetMouseButtonUpPrefix(0, ref result),
              "left click reaches the visible click-to-advance box");
        Check(!LobbyInputBlockPatches.GetMouseButtonDownPrefix(1, ref result), "right click remains blocked");
        LobbyOverlay.BlocksGameInput = true;
        Check(!LobbyInputBlockPatches.GetMouseButtonDownPrefix(0, ref result), "lobby retains mouse priority");
        LobbyOverlay.BlocksGameInput = false;
        box.RequiresClickToAdvance = false;
        Check(!LobbyInputBlockPatches.GetMouseButtonDownPrefix(0, ref result), "task prompt keeps world block");
        GameBootstrapService.BlocksPlayInput = false;
        steam.PeerLeft(new CSteamID(1));
        Check(!session.Active, "host exit ends guest session");
    }

    IEnumerator StartTurn()
    {
        IEnumerator wrapper = null;
        game.NextDay = () => wrapper = turn.WrapPassTurnCoroutine(null);
        turn.ShouldAllowGoToNextDay();
        Receive(PassTurnRequest, "turn_4_4");
        Check(turn.ReadyCount == 1, "old turn request cannot erase host vote");
        Receive(PassTurnRequest, "turn_5_5");
        MelonCoroutines.Tick(8);
        Check(wrapper != null && game.retries == 0 && log.Errors.Count == 0,
              "no false retry while the game phase lags behind the coroutine");
        Receive(PassTurnPeerDone, "morning_5");
        Receive(PassTurnPeerDone, "morning_6");
        Game.CurrentDay = 6;
        turn.OnLocalPassTurnMidpoint();
        wrapper.MoveNext();
        var wait = (IEnumerator)wrapper.Current;
        Check(wait.MoveNext() && Sent(PassTurnMorningRoster) == 1, "early next-day vote survives midpoint");
        return wait;
    }

    void Turns(bool disconnect)
    {
        Game.CurrentDay = 5;
        var wait = StartTurn();
        Receive(PassTurnRosterAck, "morning_5");
        Check(wait.MoveNext() && Sent(PassTurnMorningAllReady) == 0, "stale roster acknowledgement ignored");
        if (disconnect)
        {
            steam.Members.Remove(2);
            steam.PeerLeft(new CSteamID(2));
            Check(!wait.MoveNext() && !turn.HardBlockGameMouse, "disconnect cancels morning wait");
        }
        else
        {
            Receive(PassTurnRosterAck, "morning_6");
            Receive(PassTurnRosterAck, "morning_6");
            Check(!wait.MoveNext() && Sent(PassTurnMorningAllReady) == 1, "current roster releases once");
        }
    }

    void GuestMorning()
    {
        Game.CurrentDay = 5;
        IEnumerator wrapper = null;
        game.NextDay = () => wrapper = turn.WrapPassTurnCoroutine(null);
        Receive(PassTurnStarted, "turn_5_5");
        Game.CurrentDay = 6;
        turn.OnLocalPassTurnMidpoint();
        wrapper.MoveNext();
        var wait = (IEnumerator)wrapper.Current;
        wait.MoveNext();
        Receive(PassTurnMorningAllReady, "morning_5");
        Check(wait.MoveNext(), "previous morning cannot unlock today");
        var roster = CoopProtocol.PackMorningRoster("morning_6", Array.Empty<PipOrderPayload>());
        Receive(PassTurnMorningRoster, roster);
        Check(turn.HardBlockGameMouse && Sent(PassTurnRosterAck) == 1, "current roster acknowledged");
        Receive(PassTurnMorningAllReady, "morning_6");
        Receive(PassTurnMorningRoster, roster);
        Receive(PassTurnReadyStatus, CoopProtocol.PackDialogueReadyStatus("morning_6", 1, 2));
        Receive(PassTurnMorningAllReady, "morning_6");
        Check(!wait.MoveNext() && turn.CurrentPhase == TurnPhase.Idle && Sent(PassTurnRosterAck) == 1,
              "late roster and status cannot re-open a finished turn");
    }

    // Model the game's order: unlock mechanics, show a profile-specific
    // walkthrough, wait for its controller to close, then finish PassTurnCO.
    IEnumerator DailyTutorial(string key, Action grant, Action finish)
    {
        var controller = game.tutorialController;
        grant();
        var intro = new TutorialInstance { key = key };
        if (TutorialForceShowPatches.Prefix(controller, intro))
            controller.CurrentTutorialInstance = intro;
        TutorialForceShowPatches.Postfix(intro);
        while (controller.IsEnabled())
            yield return null;
        finish();
    }

    void TutorialAtMidpoint(string key)
    {
        Game.CurrentDay = Game.CurrentTurn = 2;
        var controller = game.tutorialController;
        var intro = new TutorialInstance { key = key };
        DotAgeCoop.ModMain.Instance = new() { TurnSync = turn, DialogueSync = dialogue };
        try
        {
            Check(TutorialForceShowPatches.Prefix(controller, intro), key + " allowed outside transition");
            int grants = 0, finishes = 0;
            IEnumerator wrapper = null;
            game.NextDay = () => wrapper = turn.WrapPassTurnCoroutine(
                DailyTutorial(key, () => grants++, () => finishes++));
            if (steam.IsHost)
            {
                turn.ShouldAllowGoToNextDay();
                Receive(PassTurnRequest, "turn_2_2");
            }
            else
                Receive(PassTurnStarted, "turn_2_2");
            Game.CurrentDay = Game.CurrentTurn = 3;
            turn.OnLocalPassTurnMidpoint();
            Check(turn.BlocksWorldInteraction && wrapper.MoveNext() && wrapper.Current is IEnumerator &&
                  grants == 1 && finishes == 1 && !controller.IsEnabled(),
                  key + " grants unlocks without a circular wait");
            var wait = (IEnumerator)wrapper.Current;
            turn.Tick(); // Unity can resume the nested coroutine on a later frame.
            Check(turn.BlocksWorldInteraction, "transition remains locked between coroutine frames");
            Check(wait.MoveNext() && turn.BlocksWorldInteraction && Sent(DialogueReady) == 0,
                  key + " does not unlock early or cast a dialogue vote");
            if (steam.IsHost)
            {
                Receive(PassTurnPeerDone, "morning_3");
                Check(Sent(PassTurnMorningRoster) == 1, "host sends the real worker roster");
                Receive(PassTurnRosterAck, "morning_3");
            }
            else
            {
                Check(Sent(PassTurnPeerDone) == 1, "guest confirms morning after tutorial");
                Receive(PassTurnMorningRoster, CoopProtocol.PackMorningRoster("morning_3", Array.Empty<PipOrderPayload>()));
                Check(Sent(PassTurnRosterAck) == 1, "guest acknowledges the roster");
                Receive(PassTurnMorningAllReady, "morning_3");
            }
            Check(!wait.MoveNext() && !turn.BlocksWorldInteraction && !turn.BlocksContextActions &&
                  TutorialForceShowPatches.Prefix(controller, intro), key + " releases workers after handshake");
        }
        finally { DotAgeCoop.ModMain.Instance = null; }
    }

    void BlockedTaskRecovery()
    {
        var controller = game.tutorialController;
        var task = new TutorialInstance { key = "tutorial_research_bar",
            tutorialTrigger = TutorialTrigger.ResearchTree_Open, completionFunction = () => false };
        controller.CurrentTutorialInstance = task;
        turn.Tick();
        Check(controller.IsEnabled(), "research tutorial retained during ordinary play");
        var wrapper = turn.WrapPassTurnCoroutine(null);
        turn.OnLocalPassTurnMidpoint();
        controller.IsPaused = true;
        turn.Tick();
        Check(controller.IsEnabled(), "paused tutorial waits until resumed");
        controller.IsPaused = false;
        turn.Tick();
        Check(!controller.IsEnabled() && controller.SectionsClosed == 1 && task.clicked == 0 &&
              OConfig.Instance.showTutorial && turn.BlocksWorldInteraction,
              "visible Research button task closes locally and preserves tutorial preference");
        controller.CurrentTutorialInstance = task;
        task.key = "cutscene_research";
        turn.Tick();
        Check(controller.IsEnabled(), "shared cutscene survives the same trigger");
        task.key = "tutorial_other";
        foreach (var trigger in new[] { TutorialTrigger.None, TutorialTrigger.Event_Acknowledged,
                     TutorialTrigger.Agepedia_Open, TutorialTrigger.Play_Time })
        {
            task.tutorialTrigger = trigger;
            turn.Tick();
            Check(controller.IsEnabled(), trigger + " is not a blocked world action");
        }
        controller.CurrentTutorialInstance = null;
        foreach (var trigger in new[] { TutorialTrigger.ResearchTree_Choose, TutorialTrigger.ResearchTree_Roll,
                     TutorialTrigger.ResearchTree_SelectTab, TutorialTrigger.Building_Placed,
                     TutorialTrigger.Building_OpenSideMenu, TutorialTrigger.Building_Activation,
                     TutorialTrigger.Pips_Free2, TutorialTrigger.Building_GrowthAction, TutorialTrigger.Turn_Passing })
        {
            task.tutorialTrigger = trigger;
            Check(!turn.ShouldStartTutorial(controller, task), trigger + " cannot block morning readiness");
        }
        TutorialController.CONTEXTUAL_TUTORIAL_IN_GAME = false;
        try { Check(turn.ShouldStartTutorial(controller, task), "dedicated tutorial remains enabled"); }
        finally { TutorialController.CONTEXTUAL_TUTORIAL_IN_GAME = true; }
        Check(wrapper.MoveNext() && ((IEnumerator)wrapper.Current).MoveNext() && Sent(PassTurnPeerDone) == 1,
              "recovered guest joins the normal morning handshake");
        steam.Members.Remove(2);
        Check(turn.ShouldStartTutorial(controller, task), "single-player tutorials are unchanged");
    }

    void Save(bool fallback, bool truncated = false, bool timeout = false, bool abandoned = false)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var ss = game.saveSystemGame;
            ss.Dir = dir.FullName;
            string path = Path.Combine(ss.Dir, LoadSyncService.CoopRecvSaveKey);
            File.WriteAllText(ss.SavePath, "local");
            if (fallback)
            {
                load.BeginClientStagedLoad(default);
                MelonCoroutines.Tick();
                Time.unscaledTime += 61;
                MelonCoroutines.Tick();
                Check(Sent(SaveTransferRequest) == 1, "missing pre-push requests a fallback");
            }
            Receive(SaveTransferBegin, CoopProtocol.PackSaveTransferBegin(4, 3, 2, "game"));
            Receive(SaveTransferChunk, CoopProtocol.PackSaveTransferChunk(1, new byte[] { 4 }));
            var first = truncated ? new byte[] { 1 } : new byte[] { 1, 2, 3 };
            Receive(SaveTransferChunk, CoopProtocol.PackSaveTransferChunk(0, first));
            Receive(SaveTransferEnd, CoopProtocol.PackSaveTransferEnd(true, ""));
            if (truncated)
            {
                MelonCoroutines.Tick();
                Check(!File.Exists(path) && Sent(SaveTransferAck) == 0 && !load.IsClientStagedLoading,
                      "short chunk cannot be saved or acknowledged");
                return;
            }
            if (abandoned)
            {
                MelonCoroutines.Tick();
                Time.unscaledTime += 181;
                MelonCoroutines.Tick();
                Check(!load.IsClientStagedLoading && game.loads == 0 && Sent(ClientInGame) == 0,
                      "host abandoned load cannot keep mouse locked indefinitely");
                return;
            }
            if (!fallback) load.BeginClientStagedLoad(default);
            Game.Ready = !timeout;
            MelonCoroutines.Tick(5);
            if (timeout)
            {
                Time.unscaledTime += 181;
                MelonCoroutines.Tick();
            }
            Check(game.loads == 1 && !load.IsClientStagedLoading && Sent(SaveTransferAck) == 1 &&
                  Sent(ClientInGame) == (timeout ? 0 : 1),
                  timeout ? "timeout never claims success" : fallback ? "fallback completes" : "pre-push racing load completes");
            Check(ss.Key == "game" && File.ReadAllText(ss.SavePath) == "local" &&
                  File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3, 4 }),
                  "original save stays untouched and save key restored");
        }
        finally { dir.Delete(true); }
    }

    static void LocalReconnect()
    {
        var log = new MelonLogger.Instance();
        var host = new LocalLobbyService(log);
        var guest = new LocalLobbyService(log);
        var session = new CoopSession(new SteamLobbyService { IsInLobby = false }, host, log);
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        try
        {
            for (int run = 0; run < 2; run++)
            {
                host.StartHost(port);
                guest.Join("127.0.0.1", port);
                var packet = CoopProtocol.Pack(Chat, CoopProtocol.StringPayload("local-" + run));
                guest.SendToHost(packet);
                Check(System.Threading.SpinWait.SpinUntil(() =>
                {
                    session.Tick();
                    return session.ChatLog.Count == run + 1;
                }, 3000) && session.HasCoopPartner && session.ChatLog.Last().EndsWith("local-" + run),
                    "loopback message on session " + (run + 1));
                guest.Leave();
                Check(System.Threading.SpinWait.SpinUntil(() =>
                {
                    session.Tick();
                    return !session.HasCoopPartner;
                }, 3000), "no phantom partner after local disconnect");
                host.Leave();
            }
        }
        finally { guest.Leave(); host.Leave(); }
    }

    static void MapChecks()
    {
        Check(!BuildingSyncRules.IsRemoval(false, false, true), "hovering a preview never demolishes a building");
        Check(!BuildingSyncRules.IsRemoval(false, true, false), "upgrade cleanup leaves replacement visible");
        Check(!BuildingSyncRules.IsRemoval(true, false, false), "reset does not replicate a demolition");
        Check(BuildingSyncRules.IsRemoval(false, false, false), "actual demolition replicates");
        var a = new BuildingPlacementPayload { TerrainI = 1, TerrainJ = 4, BuildingDefId = 8 };
        var b = new BuildingPlacementPayload { TerrainI = 2, TerrainJ = 3, BuildingDefId = 9 };
        int Hash(params BuildingPlacementPayload[] items) => BuildingSyncRules.Fingerprint(items);
        int host = Hash(a, b);
        Check(host == Hash(b, a), "different enumeration order does not trigger repairs");
        Check(host != Hash(a), "missing building detected");
        b.BuildingStage++;
        Check(host != Hash(a, b), "different construction stage detected");
        var tile = new TerrainTilePayload { TerrainI = 1, TerrainJ = 2, DefId = 3, AdditionalDefIds = new[] { 5, 7 } };
        int terrain = BuildingSyncRules.TerrainFingerprint(new[] { tile });
        tile.AdditionalDefIds = new[] { 7, 5 };
        Check(terrain == BuildingSyncRules.TerrainFingerprint(new[] { tile }), "trait ordering is cosmetic");
        tile.DefId++;
        Check(terrain != BuildingSyncRules.TerrainFingerprint(new[] { tile }), "terrain differences trigger reconciliation");
        var repair = new MapRepair();
        repair.Observe(host, Hash(a));
        Check(!repair.TakeRequest(1, true), "one in-flight placement does not cause a refresh");
        repair.Observe(host, host);
        repair.Observe(host, Hash(a));
        Check(!repair.TakeRequest(2, true), "transient disagreement cleared on convergence");
        repair.Observe(host, Hash(a));
        Check(!repair.TakeRequest(3, false) && repair.TakeRequest(4, true), "persistent difference repairs once safe");
        repair.Request();
        Check(!repair.TakeRequest(5, true) && repair.TakeRequest(17, true), "repair requests coalesced");
        repair.Request();
        repair.Reset();
        Check(!repair.TakeRequest(40, true), "no repair leaks across sessions");

        var order = new PipOrderPayload { BuildingDefId = 8, ActionBuildingDefId = 12, ExchangeId = -1 };
        var packet = CoopProtocol.PackPipOrder(order);
        Check(CoopProtocol.TryReadPipOrder(packet, out var decoded) && decoded.ActionBuildingDefId == 12 &&
              decoded.BuildingDefId == 8, "upgrade target distinct from original building");
        Check(CoopProtocol.TryReadPipOrder(packet[..^4], out var old) && old.ActionBuildingDefId == 0 &&
              old.ExchangeId == -1, "legacy order remains readable");
        var roster = CoopProtocol.PackMorningRoster("morning_1", new[] { order, old });
        Check(CoopProtocol.TryReadMorningRoster(roster, out _, out var entries) &&
              entries[0].ActionBuildingDefId == 12 && entries[1].ActionBuildingDefId == 0,
              "mixed roster records retain upgrade target boundaries");
    }

    static void MapIntegration()
    {
        var host = new Program(true);
        Game.Ready = true;
        var tile = new MapTerrain { cell = (4, 8) };
        var building = new Building { terrain = tile, CurrentBuildingStage = 3, IsWip = true };
        building.definition.ID = 5;
        tile.Building = building;
        var unrelated = new MapTerrain { cell = (1, 2) };
        Game.I.BuildingPlacementHandler.planningTerrain = unrelated;
        var world = new GameSyncService(host.session);
        world.Reject(2, tile);
        Check(host.steam.Sent.All(p => p.Target == 2) && host.Sent(BuildingPlaceRejected) == 1 &&
              host.Sent(TerrainChanged) == 1 && host.Sent(BuildingPlaced) == 1,
              "rejection repairs only the requesting guest's tile");
        Check(CoopProtocol.TryReadBuildingPlacement(host.steam.Sent.Last().Data, out var placed) &&
              placed.TerrainI == 4 && placed.TerrainJ == 8 && placed.BuildingStage == 3 &&
              placed.Flags == CoopProtocol.BuildingFlagWip, "tile correction retains stage and construction status");

        var upgrade = new BuildingDefinition { ID = 6 };
        Check(!GameSyncService.Upgrade(building, upgrade) && building.actionBuildingDef == null,
              "failed upgrade restores the previous action target");
        building.Success = true;
        Check(GameSyncService.Upgrade(building, upgrade) && building.actionBuildingDef == upgrade &&
              building.definition.ID == 5, "upgrade schedules an action on the existing building");
        GameSyncService.Remove(tile);
        Check(!tile.HasBuilding() && Game.I.BuildingPlacementHandler.planningTerrain == unrelated,
              "demolition clears tile occupancy without cancelling an unrelated preview");
        world.Reject(2, tile);
        Check(host.Sent(BuildingRemoved) == 1, "empty host tile corrects guest occupancy");

        world.Buildings = new[] { placed };
        world.Tick();
        var fingerprint = host.steam.Sent.Last();
        Check(fingerprint.Type == BuildingFingerprint && fingerprint.Data.Length == 4,
              "normal checks exchange a small fingerprint");
        world.Repair(2);
        Check(host.steam.Sent.Last().Target == 2 && host.Sent(WorldBuildingsSnapshot) == 1 &&
              host.Sent(TerrainSnapshot) == 1, "recovery sends an authoritative map to one guest");
        var guest = new Program(false);
        Game.Ready = true;
        var client = new GameSyncService(guest.session);
        client.Compare(fingerprint.Data);
        client.Tick();
        Check(guest.Sent(WorldStateRequest) == 0, "first disagreement is tolerated");
        Time.unscaledTime += 6;
        client.Compare(fingerprint.Data);
        client.Tick();
        Check(guest.Sent(WorldStateRequest) == 1 && guest.steam.Sent.Last().Target == 1,
              "persistent missing building requests repair automatically");
        client.Buildings = world.Buildings;
        for (int i = 0; i < 4; i++)
        {
            Time.unscaledTime += 6;
            client.Compare(fingerprint.Data);
            client.Tick();
        }
        Check(guest.Sent(WorldStateRequest) == 1, "healthy map stops repair traffic");
    }

    static void Main()
    {
        new Program(true).HostDialogue();
        new Program(false).GuestDialogue();
        new Program(true).Turns(false);
        new Program(true).Turns(true);
        new Program(false).GuestMorning();
        new Program(false).TutorialAtMidpoint("tutorial_research_building");
        new Program(true).TutorialAtMidpoint("tutorial_build_type");
        new Program(false).TutorialAtMidpoint("tutorial_growth_intro1");
        new Program(false).BlockedTaskRecovery();
        new Program(false).Save(false, abandoned: true);
        new Program(false).Save(false);
        new Program(false).Save(true);
        new Program(false).Save(false, truncated: true);
        new Program(false).Save(false, timeout: true);
        MapChecks();
        MapIntegration();
        DaytimeChecks();
        LocalReconnect();
        Console.WriteLine($"{passed} checks passed");
    }
}

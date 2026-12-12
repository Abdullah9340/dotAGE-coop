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

class Program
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
        dialogue.ReleaseWaitingClicks();
        Check(waiting.clicked == 1 && Sent(DialogueAdvance) == before, "F9 releases only the host click");
        var unread = Show("unread");
        Receive(DialogueReady, "guest_only");
        dialogue.ReleaseWaitingClicks();
        Check(unread.clicked == 0 && steam.Sent.Last().Target == 2 &&
              CoopProtocol.ReadString(steam.Sent.Last().Data) == "guest_only",
              "F9 releases a guest-only vote without dismissing an unread host box");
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
        FocusGroupStatics.CurrentlyFocused = null;
        dialogue.Tick();
        Receive(DialogueAdvance, box.key);
        Check(box.clicked == 1, "retry after focus clears and ignore duplicate advance");

        GameBootstrapService.BlocksPlayInput = true;
        bool result = true;
        Check(LobbyInputBlockPatches.GetMouseButtonDownPrefix(0, ref result) &&
              LobbyInputBlockPatches.GetMouseButtonPrefix(0, ref result) &&
              LobbyInputBlockPatches.GetMouseButtonUpPrefix(0, ref result),
              "left click reaches the visible click-to-advance box");
        Check(!LobbyInputBlockPatches.GetMouseButtonDownPrefix(1, ref result), "right click remains blocked");
        LobbyOverlay.BlocksGameInput = true;
        Check(!LobbyInputBlockPatches.GetMouseButtonDownPrefix(0, ref result), "lobby retains mouse priority");
        LobbyOverlay.BlocksGameInput = false;
        dialogue.ClickVisibleDialogue();
        Check(box.clicked == 2, "keyboard fallback invokes the visible dialogue");
        box.RequiresClickToAdvance = false;
        dialogue.ClickVisibleDialogue();
        Check(box.clicked == 2, "keyboard fallback leaves task prompts untouched");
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

    static void Main()
    {
        new Program(true).HostDialogue();
        new Program(false).GuestDialogue();
        new Program(true).Turns(false);
        new Program(true).Turns(true);
        new Program(false).GuestMorning();
        new Program(false).Save(false, abandoned: true);
        new Program(false).Save(false);
        new Program(false).Save(true);
        new Program(false).Save(false, truncated: true);
        new Program(false).Save(false, timeout: true);
        LocalReconnect();
        Console.WriteLine($"{passed} checks passed");
    }
}

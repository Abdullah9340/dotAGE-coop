// Minimal game, Steam and Unity surfaces for deterministic service tests.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Steamworks;
using DotAgeCoop.Net;
using DotAgeCoop.Sync;

namespace Steamworks
{
    public record struct CSteamID(ulong m_SteamID)
    {
        public static CSteamID Nil => default;
        public bool IsValid() => m_SteamID != 0;
    }
    public static class SteamUser
    {
        public static ulong Id;
        public static CSteamID GetSteamID() => new(Id);
    }
}
namespace DotAgeCoop.Lobby
{
    public class SteamLobbyService
    {
        public bool IsReady = true, IsHost, IsInLobby = true;
        public string LobbyCode => IsInLobby ? "123" : "";
        public Action LobbyChanged;
        public Action<CSteamID> PeerJoined, PeerLeft;
        public HashSet<ulong> Members = new() { 1, 2 };
        public int GetMemberCount() => IsInLobby ? Members.Count : 0;
        public CSteamID GetLobbyOwner() => new(1);
        public bool IsMember(CSteamID peer) => Members.Contains(peer.m_SteamID);
        public void LeaveLobby() { IsInLobby = false; LobbyChanged(); }
        public Queue<(CSteamID, byte[])> Inbox = new();
        public List<(ulong Target, CoopMessageType Type, byte[] Data)> Sent = new();
        public bool TryReadP2P(out CSteamID remote, out byte[] packet)
        {
            bool ok = Inbox.TryDequeue(out var item);
            (remote, packet) = item;
            return ok;
        }
        public void BroadcastP2P(byte[] packet) => SendP2P(default, packet);
        public void SendP2P(CSteamID remote, byte[] packet)
        {
            if (!CoopProtocol.TryUnpack(packet, out var type, out var data))
                throw new Exception("bad outgoing packet");
            Sent.Add((remote.m_SteamID, type, data));
        }
    }
}
namespace MelonLoader
{
    public static class MelonCoroutines
    {
        public static List<IEnumerator> Running = new();
        public static object Start(IEnumerator task) { Running.Add(task); return task; }
        public static void Stop(object task) => Running.Remove((IEnumerator)task);
        public static void Tick(int frames = 1)
        {
            while (frames-- > 0)
                foreach (var task in Running.ToArray())
                    if (!task.MoveNext()) Running.Remove(task);
        }
    }
    public class MelonLogger
    {
        public static void Warning(string s) {}
        public static void Error(string s) => throw new Exception(s);
        public class Instance
        {
            public void Msg(string s) {}
            public void Warning(string s) {}
            public List<string> Errors = new();
            public void Error(string s) => Errors.Add(s);
        }
    }
}
namespace HarmonyLib
{
    public class HarmonyPatch : Attribute { public HarmonyPatch(params object[] args) {} }
    public class HarmonyPrefix : Attribute {}
}
namespace UnityEngine
{
    public class Input {}
    public static class Time { public static float unscaledTime = 1; }
    public class Color { public static Color white; public float a; public Color(params float[] args) {} }
    public class Rect { public float x,y,width,height; public Rect(params float[] args) {} }
    public class Texture2D { public static Texture2D whiteTexture; }
    public static class Screen { public static int width,height; }
    public enum TextAnchor { MiddleCenter, MiddleRight }
    public enum FontStyle { Bold }
    public struct Vector2 { public float x,y; }
    public class GUIContent { public GUIContent(string s) {} }
    public class GUIStyle
    {
        public GUIStyle(GUIStyle s) {}
        public TextAnchor alignment; public int fontSize; public FontStyle fontStyle;
        public bool richText, wordWrap;
        public GUIStyle normal; public Color textColor;
        public Vector2 CalcSize(GUIContent c) => default;
    }
    public static class Mathf { public static float Max(float x, float y) => Math.Max(x,y); }
    public class GUI
    {
        public static GUI skin; public GUIStyle label,box;
        public static void Box(Rect r, string s, GUIStyle style) {} public static Color color;
        public static void DrawTexture(Rect r, Texture2D t) {}
        public static void Label(Rect r, string s, GUIStyle g) {}
    }
    public class GameObject { public T GetComponent<T>() => default; }
    namespace UI
    {
        public class Selectable { public bool interactable; }
        public class Graphic { public bool raycastTarget; public Color color; }
    }
}
public class FocusGroupStatics
{
    public static FocusGroupStatics CurrentlyFocused;
    public bool IgnoreSpecialFocus;
}
public enum TutorialTrigger
{
    None, Building_Activation, Building_Deactivation, Building_GrowthAction,
    Building_SpecialEffectRemoval, Building_OpenSideMenu, Building_Type_Chosen_Research,
    Building_Subtype_Chosen_Research, Building_Chosen_Science, Building_Placed,
    ResearchTree_Open, ResearchTree_Choose, ResearchTree_Roll, ResearchTree_SelectTab,
    Terrain_Select, Pips_Free2, Turn_Passing, Event_Acknowledged, Play_Time, Agepedia_Open
}
public class OConfig
{
    public static OConfig Instance = new();
    public bool showTutorial = true;
}
public class TutorialInstance
{
    public string key,name;
    public TutorialTrigger tutorialTrigger;
    public bool enabled = true;
    public int clicked;
    public bool RequiresClickToAdvance = true;
    public Func<bool> completionFunction;
    public Action AfterComplete;
    public void Complete(bool forceCompletion) { clicked++; AfterComplete?.Invoke(); }
}
public class TutorialMessage
{
    public TutorialMessage textUI;
    public bool IsCompleted() => true;
}
public class TutorialController
{
    public static bool CONTEXTUAL_TUTORIAL_IN_GAME = true;
    public bool IsPaused;
    public int SectionsClosed;
    public TutorialInstance CurrentTutorialInstance;
    public TutorialMessage message;
    public bool IsEnabled() => CurrentTutorialInstance != null;
    public bool IsCurrentlyShowing() => CurrentTutorialInstance != null;
    public void SkipTutorial(bool endSection)
    {
        if (!endSection) throw new Exception("Expected section-only skip");
        SectionsClosed++;
        OConfig.Instance.showTutorial = false;
        CurrentTutorialInstance = null;
    }
}
public class JSONSaveSystem
{
    public string Dir, Key = "game";
    public void ForceSaveKey(string key) => Key = key;
    public string SavePath => Path.Combine(Dir, Key);
    public string NoPrefixSavePath => SavePath;
}
public partial class Game
{
    public static Game I;
    public static bool Ready;
    public static int CurrentDay = 5, CurrentTurn = 5;
    public Game EventsTreeMenu, GameCutscenesHandler, mapController, passTurnController,
        dayTimeAnimation, buildingActionMenu, SaveGameData, startGameController;
    public bool IsGeneratingGame, isActiveAndEnabled, SkipCurrentCutscene, isNarrating, IsCurrentlyLoading,
        hasPlacedFirst, isPerformingFirstPlacement;
    public BuildingPlacementHandler BuildingPlacementHandler = new();
    public UnityEngine.GameObject nextDayButton;
    public TutorialController tutorialController = new();
    public JSONSaveSystem saveSystemGame = new();
    public int retries, loads;
    public Action NextDay;
    public void GoToNextDay() => NextDay();
    public void PassTurn() => retries++;
    public bool IsAnyPassTurnTime() => false;
    public bool IsPlayTime() => true;
    public bool IsPassNightTime() => false;
    public bool IsHidden() => true;
    public void Hide() {}
    public bool GameIsStarted() => Ready;
    public void SetJustLoaded() {}
    public void LoadGame_Immediate(bool checkSaveProfile) => loads++;
    public void Save_Immediate(Game g) {}
}
namespace DotAgeCoop.Hooks
{
    public class CutsceneSyncPatches { public static void TryForceCloseEventsTree() {} }
}
namespace DotAgeCoop.UI { public class LobbyOverlay { public static bool BlocksGameInput; } }
namespace DotAgeCoop.Sync
{
    public class HardSyncService { public static bool BlocksPlayInput; }
    public class GameBootstrapService
    {
        public static bool BlocksPlayInput;
        public static bool ClientShouldIgnoreRemoteGameplaySync() => false;
        public static void ApplyHostConfigPublic(GameBootstrapPayload data) {}
    }
}
namespace DotAgeCoop
{
    public class ModMain
    {
        public static ModMain Instance;
        public ModMain Bootstrap, EventSync, GameSync, HardSync, ResearchSync, ScalesSync, PipOrders;
        public TurnSyncService TurnSync;
        public DialogueSyncService DialogueSync;
        public bool IsPeerLoadWaitActive, IsClientWaitingEventStage, IsEventDialogueSolo, IsActive;
        public void ForceUnstick(string s) {}
        public void MarkDirty() {}
        public void MarkScalesDirty() {}
        public void NotifyHostDayAdvanced(int d) {}
        public void BroadcastWorldBuildingsSnapshot() {}
        public void SendBuildingsTo(CSteamID id) {}
        public void SendResourcesAndFoodTo(CSteamID id) {}
        public void BroadcastSnapshotImmediate() {}
        public void SendSnapshotTo(CSteamID id) {}
        public void BroadcastScalesSnapshotImmediate(bool forceDuringPassTurn) {}
        public void BroadcastResourcesSnapshot(bool forceDuringPassTurn) {}
        public void BroadcastFoodSnapshot() {}
        public void ScheduleRetetherPasses(string s) {}
        public void RefreshFoodUiFromCache() {}
        public void ScheduleFoodUiRefresh(float t) {}
        public void ApplyMorningRoster(PipOrderPayload[] entries) {}
        public byte[] BuildMorningRosterPacket(string id, out int count) { count = 0; return null; }
    }
}

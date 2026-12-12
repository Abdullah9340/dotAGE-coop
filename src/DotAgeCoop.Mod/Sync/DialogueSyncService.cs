using System;
using System.Collections.Generic;
using MelonLoader;
using Steamworks;
using DotAgeCoop.Net;
using UnityEngine;

namespace DotAgeCoop.Sync
{

    public sealed class DialogueSyncService
    {
        private readonly CoopSession _session;
        private readonly MelonLogger.Instance _log;
        private readonly Dictionary<ulong, string> _readyPeers = new Dictionary<ulong, string>();

        private string _activeStepId = string.Empty;
        private string _hostStepId = string.Empty;
        private string _localOpenedStepId = string.Empty;
        private bool _localReady;
        private bool _allowNextComplete;
        private bool _advancing;
        private int _readyCount;
        private int _neededCount = 1;
        private float _readyDeadline;
        private float _nextReadyResendAt;
        private string _pendingAdvanceStepId = string.Empty;
        private float _pendingAdvanceUntil;

        public bool ShowWaitingPrompt
        {
            get
            {
                if (!_session.Active || !_session.HasCoopPartner)
                    return false;

                if (ModMain.Instance != null && ModMain.Instance.Bootstrap != null &&
                    ModMain.Instance.Bootstrap.IsPeerLoadWaitActive)
                    return false;
                return _localReady && !_advancing &&
                       _neededCount > 1 && _readyCount < _neededCount;
            }
        }

        public int ReadyCount { get { return _readyCount; } }
        public int NeededCount { get { return _neededCount; } }

        public bool HostIsAheadOfLocalOpen()
        {
            if (!_session.Active || _session.IsHost || !_session.HasCoopPartner)
                return false;

            string hostStep = !string.IsNullOrEmpty(_hostStepId) ? _hostStepId : _activeStepId;
            if (string.IsNullOrEmpty(hostStep))
                return false;

            if (string.IsNullOrEmpty(_localOpenedStepId))
            {
                try
                {
                    if (Game.I != null && Game.I.tutorialController != null &&
                        Game.I.tutorialController.IsCurrentlyShowing())
                    {
                        string cur = SafeStepId(Game.I.tutorialController.CurrentTutorialInstance);
                        if (!string.IsNullOrEmpty(cur) &&
                            string.Equals(cur, hostStep, StringComparison.Ordinal))
                            return false;
                        if (!string.IsNullOrEmpty(cur) &&
                            !string.Equals(cur, hostStep, StringComparison.Ordinal))
                            return true;
                    }

                    if (Game.I != null && Game.I.EventsTreeMenu != null &&
                        Game.I.EventsTreeMenu.isActiveAndEnabled)
                        return true;
                }
                catch
                {
                }
                return false;
            }

            if (string.Equals(hostStep, _localOpenedStepId, StringComparison.Ordinal))
                return false;

            if (!string.IsNullOrEmpty(_pendingAdvanceStepId) &&
                string.Equals(_pendingAdvanceStepId, _localOpenedStepId, StringComparison.Ordinal))
                return false;

            return true;
        }

        public DialogueSyncService(CoopSession session, MelonLogger.Instance log)
        {
            _session = session;
            _log = log;
            _session.MessageReceived += OnMessage;
            _session.LobbyEnded += OnReturnedToMain;
            _session.PeerLeft += OnPeerLeft;
        }

        private void OnPeerLeft(ulong id)
        {
            _readyPeers.Remove(id);
            if (!_session.HasCoopPartner)
                ClearWaitingGate("partner-left");
            else if (_session.IsHost && _localReady)
                MarkReady(_session.SelfId, _activeStepId);
        }

        public void OnReturnedToMain()
        {
            ClearWaitingGate("return-to-main");
        }

        public void ClearWaitingGate(string reason)
        {
            _activeStepId = string.Empty;
            _hostStepId = string.Empty;
            _localOpenedStepId = string.Empty;
            _localReady = false;
            _allowNextComplete = false;
            _advancing = false;
            _readyCount = 0;
            _neededCount = 1;
            _readyDeadline = 0f;
            _nextReadyResendAt = 0f;
            _pendingAdvanceStepId = string.Empty;
            _pendingAdvanceUntil = 0f;
            _readyPeers.Clear();
            if (!string.IsNullOrEmpty(reason))
                _log.Msg("[Dialogue] Cleared waiting gate (" + reason + ")");
        }

        public void ForceAbortWait(string reason)
        {
            if (_session.IsHost)
                return;

            string stepId = !string.IsNullOrEmpty(_activeStepId)
                ? _activeStepId
                : _localOpenedStepId;

            ClearWaitingGate(null);
            _log.Warning("[Dialogue] Force abort wait (" +
                         (string.IsNullOrEmpty(reason) ? "?" : reason) + ")");

            try
            {
                _allowNextComplete = true;
                _advancing = true;
                TryForceCompleteNow(stepId);
            }
            catch (Exception ex)
            {
                _log.Warning("[Dialogue] Force abort complete failed: " + ex.Message);
            }
            finally
            {
                _allowNextComplete = false;
                _advancing = false;
            }
        }

        internal static TutorialInstance VisibleDialogue()
        {
            TutorialController tc = Game.I != null ? Game.I.tutorialController : null;
            return tc != null && tc.IsCurrentlyShowing() ? tc.CurrentTutorialInstance : null;
        }

        // Use the same Complete path as the advance button, including text reveal,
        // special focus checks and Harmony's ordinary co-op readiness vote.
        public void ClickVisibleDialogue()
        {
            if (!_session.Active || !_session.HasCoopPartner || _advancing ||
                HardSyncService.BlocksPlayInput)
                return;
            var current = VisibleDialogue();
            if (current != null && current.RequiresClickToAdvance && current.completionFunction == null)
                current.Complete(forceCompletion: false);
        }

        // A host can release only clicks already made. Never send a blanket advance:
        // the original client completes whichever prompt is visible when it arrives.
        public void ReleaseWaitingClicks()
        {
            if (!_session.Active || !_session.IsHost || !_session.HasCoopPartner ||
                HardSyncService.BlocksPlayInput || _advancing)
                return;

            ulong self = _session.SelfId;
            foreach (var vote in new Dictionary<ulong, string>(_readyPeers))
            {
                if (vote.Key == self)
                    continue;
                _readyPeers.Remove(vote.Key);
                _session.SendTo(new CSteamID(vote.Key), CoopMessageType.DialogueAdvance,
                    CoopProtocol.StringPayload(vote.Value));
                _log.Msg("[Dialogue] Host released peer click for " + vote.Value);
            }

            _readyCount = CountVotes(_activeStepId);
            if (_localReady && _activeStepId == SafeStepId(VisibleDialogue()))
            {
                _log.Msg("[Dialogue] Host released local click for " + _activeStepId);
                ApplyAdvance(_activeStepId);
            }
        }

        public void Tick()
        {
            if (!_session.Active || !_session.HasCoopPartner)
            {
                if (_localReady || _readyPeers.Count != 0 || _activeStepId.Length != 0 ||
                    _hostStepId.Length != 0 || _pendingAdvanceStepId.Length != 0)
                    ClearWaitingGate("partner-left");
                return;
            }

            if (!_session.IsHost &&
                ModMain.Instance != null && ModMain.Instance.TurnSync != null &&
                ModMain.Instance.TurnSync.ShouldAbortPassTurnWaits &&
                (ShowWaitingPrompt ||
                 (Game.I != null && Game.I.tutorialController != null &&
                  Game.I.tutorialController.IsCurrentlyShowing())))
            {
                ForceAbortWait("tick-host-ahead");
            }

            if (!_session.IsHost && HostIsAheadOfLocalOpen())
            {
                try
                {
                    DotAgeCoop.Hooks.CutsceneSyncPatches.TryForceCloseEventsTree();
                }
                catch
                {
                }
            }

            if (_pendingAdvanceStepId.Length != 0)
            {
                if (Time.unscaledTime >= _pendingAdvanceUntil)
                {
                    _log.Warning("[Dialogue] Retry expired: " + _pendingAdvanceStepId);
                    ClearWaitingGate(null);
                }
                else if (_pendingAdvanceStepId == SafeStepId(VisibleDialogue()))
                    ApplyAdvance(_pendingAdvanceStepId);
                return;
            }

            if (!_session.IsHost && _localReady && !_advancing &&
                _neededCount > 1 &&
                Time.unscaledTime >= _nextReadyResendAt)
            {
                _nextReadyResendAt = Time.unscaledTime + 2f;
                try
                {
                    string id = string.IsNullOrEmpty(_activeStepId) ? "dialogue" : _activeStepId;
                    _session.SendToHost(CoopMessageType.DialogueReady, CoopProtocol.StringPayload(id));
                }
                catch
                {
                }
            }

            if (_session.IsHost && _localReady && !_advancing &&
                _neededCount > 1 && _readyCount < _neededCount &&
                _readyDeadline > 0f && Time.unscaledTime >= _readyDeadline)
            {
                _log.Warning("[Dialogue] Still waiting " + _readyCount + "/" + _neededCount +
                             " for " + _activeStepId + " — resend (no force-advance)");
                byte[] statusPayload = CoopProtocol.PackDialogueReadyStatus(
                    string.IsNullOrEmpty(_activeStepId) ? _hostStepId : _activeStepId,
                    _readyCount,
                    _neededCount);
                _session.Broadcast(CoopMessageType.DialogueReadyStatus, statusPayload);

                _readyDeadline = Time.unscaledTime + 20f;
            }
        }

        // Tutorial progress belongs to the local profile. A partner may never see this step.
        private static bool IsLocalTutorial(string stepId)
        {
            return !string.IsNullOrEmpty(stepId) &&
                   stepId.StartsWith("tutorial_", StringComparison.Ordinal);
        }

        public void OnDialogueShown(TutorialInstance instance)
        {
            if (!_session.Active || !_session.HasCoopPartner || instance == null)
                return;

            string stepId = SafeStepId(instance);
            if (string.IsNullOrEmpty(stepId) || IsLocalTutorial(stepId))
                return;

            if (IsHostSoloLoadingNarration(instance))
                return;

            if (_localOpenedStepId == stepId && _activeStepId == stepId)
                return;

            _activeStepId = stepId;
            _localOpenedStepId = stepId;
            _localReady = false;
            _neededCount = Math.Max(1, _session.CoopMemberCount);
            _readyDeadline = 0f;
            _pendingAdvanceStepId = string.Empty;
            if (_session.IsHost)
            {
                _hostStepId = stepId;
                // The guest can finish reading before the host even opens the box.
                _readyPeers.Remove(_session.SelfId);
            }
            _readyCount = CountVotes(stepId);

            _log.Msg("[Dialogue] Step open: " + stepId);
        }

        public bool ShouldAllowComplete(TutorialInstance instance, bool forceCompletion)
        {
            if (!_session.Active || !_session.HasCoopPartner)
                return true;

            if (IsLocalTutorial(SafeStepId(instance)))
                return true;

            if (_allowNextComplete || _advancing)
                return true;

            try
            {
                if (ModMain.Instance != null && ModMain.Instance.EventSync != null &&
                    ModMain.Instance.EventSync.IsEventDialogueSolo)
                    return true;
            }
            catch
            {
            }

            if (IsHostSoloLoadingNarration(instance))
                return true;

            try
            {
                if (Game.I != null && Game.I.GameCutscenesHandler != null &&
                    Game.I.GameCutscenesHandler.SkipCurrentCutscene)
                {

                    string skipId = SafeStepId(instance);
                    if (string.IsNullOrEmpty(skipId))
                        skipId = _activeStepId;
                    if (string.IsNullOrEmpty(skipId))
                        skipId = "dialogue";
                    RequestLocalReady(skipId);
                    return false;
                }
            }
            catch
            {
            }

            if (!forceCompletion)
            {
                try
                {
                    TutorialMessage msg = Game.I != null && Game.I.tutorialController != null
                        ? Game.I.tutorialController.message
                        : null;
                    if (msg != null && msg.textUI != null && !msg.textUI.IsCompleted())
                        return true;
                }
                catch
                {
                    return true;
                }
            }

            string stepId = SafeStepId(instance);
            if (string.IsNullOrEmpty(stepId))
                stepId = _activeStepId;
            if (string.IsNullOrEmpty(stepId))
                stepId = "dialogue";

            RequestLocalReady(stepId);
            return false;
        }

        private static bool IsHostSoloLoadingNarration(TutorialInstance instance)
        {
            try
            {
                if (Game.I != null && Game.I.mapController != null && Game.I.mapController.isNarrating)
                    return true;
            }
            catch
            {
            }

            string key = SafeStepId(instance);
            if (string.IsNullOrEmpty(key))
                return false;

            string k = key.ToLowerInvariant();
            if (k.StartsWith("cutscene_loading") || k.StartsWith("cutscene_resume"))
                return true;

            if (k.StartsWith("loading") && k.Length <= 8 && char.IsDigit(k[k.Length - 1]))
                return true;

            if (k.StartsWith("resume") && k.Length <= 7 && char.IsDigit(k[k.Length - 1]))
                return true;

            return false;
        }

        private void RequestLocalReady(string stepId)
        {
            if (_localReady && _activeStepId == stepId)
                return;

            _activeStepId = stepId;
            _localOpenedStepId = stepId;
            _localReady = true;
            _neededCount = Math.Max(1, _session.CoopMemberCount);
            _readyCount = Math.Max(_readyCount, 1);
            _nextReadyResendAt = Time.unscaledTime + 2f;
            if (_session.IsHost)
                _readyDeadline = Time.unscaledTime + 25f;

            _log.Msg("[Dialogue] Local ready for " + stepId + " (need " + _neededCount + ")");

            if (_session.IsHost)
                MarkReady(_session.SelfId, stepId);
            else
                _session.SendToHost(CoopMessageType.DialogueReady, CoopProtocol.StringPayload(stepId));
        }

        private void OnMessage(CSteamID remote, CoopMessageType type, byte[] payload)
        {
            if (!_session.Active || !_session.HasCoopPartner)
                return;

            switch (type)
            {
                case CoopMessageType.DialogueReady:
                    if (!_session.Active || !_session.IsHost)
                        return;
                    string readyStep = CoopProtocol.ReadString(payload);
                    if (IsLocalTutorial(readyStep))
                    {
                        // An original 0.1.179 client waits for the host even on its own tutorial.
                        // Acknowledge only that client without voting on a shared cutscene.
                        _session.SendTo(remote, CoopMessageType.DialogueAdvance, payload);
                        return;
                    }
                    MarkReady(remote.m_SteamID, readyStep);
                    break;

                case CoopMessageType.DialogueReadyStatus:
                    DialogueReadyStatusPayload status;
                    if (!CoopProtocol.TryReadDialogueReadyStatus(payload, out status))
                        return;
                    if (_session.IsHost || string.IsNullOrEmpty(status.StepId) || IsLocalTutorial(status.StepId))
                        return;
                    _hostStepId = status.StepId;
                    // A progress report is not a local vote. Keep retrying the actual click.
                    if (_localReady && status.StepId != _activeStepId)
                        return;
                    _readyCount = status.ReadyCount;
                    _neededCount = Math.Max(1, status.NeededCount);

                    if (!_session.IsHost && HostIsAheadOfLocalOpen())
                    {
                        try
                        {
                            DotAgeCoop.Hooks.CutsceneSyncPatches.TryForceCloseEventsTree();
                        }
                        catch
                        {
                        }
                    }
                    break;

                case CoopMessageType.DialogueAdvance:
                    if (!_session.IsHost)
                        ApplyAdvance(CoopProtocol.ReadString(payload));
                    break;
            }
        }

        private int CountVotes(string stepId)
        {
            int count = 0;
            foreach (string vote in _readyPeers.Values)
                if (vote == stepId)
                    count++;
            return count;
        }

        private void MarkReady(ulong peerId, string stepId)
        {
            if (_pendingAdvanceStepId == stepId || peerId == 0 || string.IsNullOrEmpty(stepId))
                return;

            _readyPeers[peerId] = stepId;
            if (peerId == _session.SelfId)
                _hostStepId = stepId;
            if (_hostStepId != stepId)
                return;

            int needed = Math.Max(1, _session.CoopMemberCount);
            int ready = CountVotes(stepId);
            _readyCount = ready;
            _neededCount = needed;
            _activeStepId = stepId;
            if (_readyDeadline <= 0f)
                _readyDeadline = Time.unscaledTime + 25f;

            _log.Msg("[Dialogue] Ready " + ready + "/" + needed + " for " + stepId);

            byte[] statusPayload = CoopProtocol.PackDialogueReadyStatus(stepId, ready, needed);
            _session.Broadcast(CoopMessageType.DialogueReadyStatus, statusPayload);

            if (_localReady && ready >= needed)
                HostAdvance(stepId);
        }

        private void HostAdvance(string stepId)
        {
            _log.Msg("[Dialogue] All ready — advance " + stepId);
            // Consume exactly this step's votes before Complete can show the next box.
            foreach (var vote in new Dictionary<ulong, string>(_readyPeers))
                if (vote.Value == stepId)
                    _readyPeers.Remove(vote.Key);
            _session.Broadcast(CoopMessageType.DialogueAdvance, CoopProtocol.StringPayload(stepId));
            ApplyAdvance(stepId);
        }

        private void ApplyAdvance(string stepId)
        {
            // Reliable transport can still deliver an old advance after a new box opens.
            if (_advancing || !_localReady || string.IsNullOrEmpty(stepId) || stepId != _activeStepId)
                return;

            if (_pendingAdvanceStepId.Length == 0)
            {
                _pendingAdvanceStepId = stepId;
                _pendingAdvanceUntil = Time.unscaledTime + 8f;
            }

            _advancing = true;
            try
            {
                _allowNextComplete = true;
                if (!TryForceCompleteNow(stepId))
                    return;

                // Complete can synchronously show the next step. Preserve its state.
                if (_activeStepId == stepId)
                {
                    _readyPeers.Remove(_session.SelfId);
                    _localReady = false;
                    _activeStepId = _localOpenedStepId = _hostStepId = string.Empty;
                    _readyCount = 0;
                    _readyDeadline = 0f;
                }
                _pendingAdvanceStepId = string.Empty;
            }
            catch (Exception ex)
            {
                _log.Error("[Dialogue] Advance failed: " + ex);
                ClearWaitingGate(null);
            }
            finally
            {
                _allowNextComplete = false;
                _advancing = false;
            }
        }

        private static bool TryForceCompleteNow(string stepId)
        {
            TutorialInstance current = VisibleDialogue();
            if (current == null || string.IsNullOrEmpty(stepId) || IsLocalTutorial(stepId) ||
                SafeStepId(current) != stepId || IsHostSoloLoadingNarration(current))
                return false;
            var events = ModMain.Instance?.EventSync;
            if (events != null && (events.IsClientWaitingEventStage || events.IsEventDialogueSolo))
                return false;

            // The game silently ignores Complete while special focus blocks it.
            if (FocusGroupStatics.CurrentlyFocused != null &&
                FocusGroupStatics.CurrentlyFocused.IgnoreSpecialFocus)
                return false;

            current.Complete(forceCompletion: true);
            return true;
        }

        private static string SafeStepId(TutorialInstance instance)
        {
            try
            {
                if (instance == null)
                    return string.Empty;
                if (!string.IsNullOrEmpty(instance.key))
                    return instance.key;
                return instance.name;
            }
            catch
            {
                return string.Empty;
            }
        }

        public void DrawWaitingOverlay()
        {
            if (!ShowWaitingPrompt)
                return;

            float w = 420f;
            float h = 48f;
            Rect r = new Rect((Screen.width - w) * 0.5f, Screen.height * 0.18f, w, h);

            Color prev = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.72f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = Color.white;

            string text = "Dialogue: ready… (" + _readyCount + "/" + _neededCount + ")";
            if (_session.IsHost)
                text += "   F9: release waiting clicks";
            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.alignment = TextAnchor.MiddleCenter;
            style.fontSize = 18;
            style.fontStyle = FontStyle.Bold;
            style.normal.textColor = new Color(1f, 0.92f, 0.75f, 1f);
            GUI.Label(r, text, style);
            GUI.color = prev;
        }
    }
}

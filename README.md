# DotAge-coop

**Shared-settlement online co-op for [dotAGE](https://store.steampowered.com/app/638510/dotAGE/).**

Build, research, assign pips, survive disasters, and progress through the ages together in a single shared settlement.

> ## ⚠️ **Early Development!**
>
> DotAge-coop is still experimental.
>
> Bugs, desyncs, crashes, incomplete features, and save incompatibilities may occur.
>
> Save files, memories and profile progression can be affected.

**It is strongly recommended to use a secondary profile (B or C) instead of your main profile!**

---

## Features


| Area            | What syncs                                                          |
| --------------- | ------------------------------------------------------------------- |
| **Lobby**       | Steam friends, invites, lobby codes, or local TCP                   |
| **World**       | Buildings, resources, food bans, terrain changes                    |
| **Pips**        | Orders, appearance, morning rosters                                 |
| **Progression** | Research, memories, scales                                          |
| **Events**      | Omens, arrivals, boons — host rolls; clients mirror                 |
| **Turns**       | Shared Pass Turn + morning barriers (everyone ready → continue)     |
| **Dialogue**    | Cutscenes / tutorials advance when all players click through        |
| **QoL**         | Live cursors, in-game chat, New Game / Load Game with save transfer |


**Model:** the host owns the simulation (RNG, events, commits).

---



## Requirements

- A working **dotAGE** installation (tested on 1.10.4 GOG version)
- **[Steam](https://store.steampowered.com/)** running (even if it's the GOG version)
- **[MelonLoader](https://github.com/LavaGang/MelonLoader) 0.7.x** (tested on v0.7.3)



## Install



### 1. Configure Steam AppID

> ⚠️ Both players must use the same AppID or they will not be able to see each other's lobbies.

Edit or create:

```text
<game>/UserData/DotAgeCoop/steam_appid.txt
```

**Steam version of dotAGE:**

- set text of `steam_appid.txt` to `638510`

**GOG version of dotAGE: (default)**

- set text of `steam_appid.txt` to `480`



### 2. MelonLoader

If MelonLoader is not installed yet:

1. Download [MelonLoader](https://github.com/LavaGang/MelonLoader/releases)
2. Extract into the DotAGE folder so `version.dll` and `MelonLoader\` sit next to `dotAge.exe` (or check [Installation](https://github.com/LavaGang/MelonLoader#install))
3. Launch the game once so MelonLoader can generate its folders



### 3. The mod

- Download [realease build](https://github.com/widugastir/dotAGE-coop/releases) and place `DotAgeCoop.dll` into `<game>/Mods/` (create if not exists)



## How to play

1. Both players start **Steam**, then DotAGE with the mod loaded.
2. Press **F8** to open the lobby overlay.
3. The host selects **Steam friends → Host a friends-only lobby**.
4. Friends select **Join** next to a player in the lobby. If the lobby is missing, the host can use **Invite friends** or **Steam overlay** to send an invite. Both players should use the same build and Steam App ID.
5. Host starts a **New Game** or **Load Game**. Clients should already be in the lobby.
6. Play the shared settlement. **Pass Turn** is gated so everyone is ready before the night/morning continues.

For a code lobby, select **Lobby code → Host a code lobby** and share **Copy code** with the other player. They can use **Lobby code → Paste → Join lobby**. Code lobbies can appear in matchmaking searches. The friends-only option limits access to Steam friends and invitees.

For local testing with two copies on one computer, choose **F8 → Local**, then **Host Local** on one copy and **Join Local** on the other.

The host sends periodic daytime updates for workers, remaining harvests and event gems. Both players need the update for these repairs. During the morning transition, the game can mark interactive Research, Building and Growth tutorials complete so a locked action cannot hold up the group.

---



## Host tools

While hosting a lobby, the host has a few shortcuts meant for **new profiles** (so you are not stuck starting from zero progress):

- **Memories:** in the memories menu during a game, **hold Shift** and pick a memory to unlock it. The unlock applies to **everyone in the lobby**.
- **Research:** in the research menu, the host gets a button at the top to **reveal all research branches**. This only unlocks branch visibility (branches start hidden) — it does **not** grant the researches themselves.

---



## License & credits

- **Mod code:** free to use and fork.
- **dotAGE** is © CKC Games / Michele Pirovano.
- This project is an unofficial fan mod and is not affiliated with the publisher.


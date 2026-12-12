# Session regression checks

Run `dotnet run --project tools/Regression/Regression.csproj` from the repository root with the .NET 8 SDK. This project has no package dependencies. It compiles the actual dialogue, input patch, turn, load, building recovery, session, local transport and protocol sources directly. It never invokes the mod project's deployment target.

The runner uses simulated Unity frames, game objects and Steam packets. It uses a temporary directory for save transfers and briefly opens an ephemeral loopback port for the reconnect test. It checks the input prefix and dialogue confirmation path directly. It cannot exercise Harmony interception, engine tile logic, Steam callbacks or the game UI.

## In-game checks before regular use

Back up the run first. Try a fresh run on two devices and keep the log from each one.

1. Create a Steam lobby and join it. Check that only one join starts on the guest. Have one player use a profile that has already seen the tutorial.
2. In an intro, let the guest finish reading first. Reverse the order on the next step. Confirm both advance exactly once. Only the player who sees a tutorial should need to dismiss it.
3. Leave a shared prompt open for at least 15 seconds while the other player clicks. It should wait. Then test a prompt appearing on only one screen. A confirmed one-sided click should finish automatically without closing unrelated text.
4. Move a placement preview across several empty tiles. Check that no removal messages appear in the host log. Confirm a building while the guest is previewing a different tile. Check both maps, then demolish and rebuild on the same tile. Try an upgrade and verify the existing building stays until the upgrade completes.
5. In a disposable session, delay a guest's load until after construction begins. Wait through two map checks in ordinary daytime play and compare the tile and construction progress.
6. Finish a day with a long event. Confirm both players reach the same day and see the same resources. Try disconnecting during a wait on a disposable run.
7. Rejoin in a fresh lobby and load a backed-up save. Verify that the guest's own normal save remains available. Repeat with an original 0.1.179 guest for compatibility.
8. With both players on Auto Sync 2 and a fresh guest profile, finish the day that unlocks Research. Confirm both reach the map, can open Research, and can assign workers after the morning handshake. Repeat for Building and Growth. The daily flow can record those walkthroughs as completed. The global tutorial preference should remain unchanged.

9. Compare a partly harvested field, a depleted field, and the Fear and Hope percentages after an event. Move a worker between fields, then unassign them. Verify both clients agree after six seconds of normal daytime play. Check that the next morning grants output once.
10. Join from a friend's row, then try a direct invite with the overlay disabled. Test a full lobby and a host who closes the lobby while the guest is browsing. Verify a code lobby still works and a local session cannot be replaced by an incoming Steam invite.

For an isolated Windows mod build, set `DOTAGE_DIR` and override `-p:ModsDir=...` with an absolute staging directory. By default the mod project copies the output into the game installation.

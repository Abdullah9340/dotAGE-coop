# Session regression checks

Run `dotnet run --project tools/Regression/Regression.csproj` from the repository root with the .NET 8 SDK. This project has no package dependencies. It compiles the actual dialogue, input patch, turn, load, session, local transport and protocol sources directly. It never invokes the mod project's deployment target.

The runner uses simulated Unity frames, game objects and Steam packets. It uses a temporary directory for save transfers and briefly opens an ephemeral loopback port for the reconnect test. It checks the input prefix and keyboard handler directly. It cannot exercise Harmony interception, OS shortcuts, Steam callbacks or the game UI.

## In-game checks before regular use

Back up the run first. Try a fresh run on two devices and keep the log from each one.

1. Create a Steam lobby and join it. Check that only one join starts on the guest. Have one player use a profile that has already seen the tutorial.
2. In an intro, let the guest finish reading first. Reverse the order on the next step. Confirm both advance exactly once. Only the player who sees a tutorial should need to dismiss it.
3. Close the F8 overlay. Try F10 on a click-to-advance line. It should reveal the text or register the usual click. Check that it does nothing on a task prompt. If just one player has a shared prompt and already clicked, try F9 on the host after both players agree. Check that the other player's unread prompt stays open.
4. Finish a day with a long event. Confirm both players reach the same day and see the same resources. Try disconnecting during a wait on a disposable run.
5. Rejoin in a fresh lobby and load a backed-up save. Verify that the guest's own normal save remains available. Repeat with an original 0.1.179 guest for compatibility.

For an isolated Windows mod build, set `DOTAGE_DIR` and override `-p:ModsDir=...` with an absolute staging directory. By default the mod project copies the output into the game installation.

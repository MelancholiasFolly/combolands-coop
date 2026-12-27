# Combolands Coop

An unofficial mod that lets two Steam friends build one city together in [Combolands](https://store.steampowered.com/app/4075620/). One player hosts, and either of you can place the next building.

This is a fan project. It isn't made or supported by the makers of Combolands. You both need to own the game on Steam.

**Status: beta.** Version 0.7.0 was played over Steam by two people. Everything since then has only been tested with two copies on one PC. Version 0.9.1 changed how the mod connects over Steam (friends only, through Steam's relay servers), and that hasn't been tried between two real players yet.

## Install

Both players do this, with the same mod version and the same game version.

1. Close Combolands.
2. Download `BepInEx_win_x64_5.4.23.6.zip` from the [BepInEx release page](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6). BepInEx is the mod loader.
3. In Steam, right-click Combolands, then Manage, then Browse local files. Unzip BepInEx into that folder, so that `winhttp.dll` sits next to `Combolands.exe`.
4. Unzip `CombolandsCoop-….zip` from this repository's Releases page into the same folder.

To remove it, delete `BepInEx`, `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version` and `changelog.txt` from the game folder.

## Play

1. Both start the game from Steam. Press **F8** for the co-op window.
2. The host starts or continues a run, clicks **Host**, then **Invite friend**.
3. The friend accepts the Steam invite.

If the friend drops out, invite them again, or they can press F8 and click **Rejoin your friend**. If the host drops out, the host continues the run from its last save, hosts again and sends a new invite.

**The friend should restart the game before playing solo again.** Their own saving is off until then. The mod reminds them.

## What you share

- One city, score, gold, heirlooms, items, council votes, rerolls, removes and dismisses.
- Each player gets their own three buildings, and a see-through panel shows what the other one has.
- In the shop, in packs and at the council, whoever clicks first decides.
- When a run ends, the friend gets the same experience, win and achievements on their own profile.

Only the host can skip for gold, bribe, complete a milestone early, claim a council reward, and open or leave the shop. Turns aren't enforced: whoever places first uses the week.

## Safety

**Play with people you trust.** Your friend can spend the gold, sell items and remove buildings in the shared city.

- **Who can join:** the lobby is for the host's Steam friends and holds two. Any of the host's Steam friends can take the free place, not only the one invited. The mod won't exchange game data with anyone who isn't on your Steam friends list.
- **IP addresses:** the mod turns off Steam's direct connections, so the game data goes through Steam's relay servers and neither player's game is given the other's address. The mod uses no other servers and collects nothing.
- **What the other player can send:** only game moves and game data. The mod never runs code or opens files that the other side names. Oversized and damaged data is refused, but a deliberately altered copy could still upset or crash your game.
- **The friend's saves:** the friend's game saves nothing during co-op. When a run ends, the mod adds the result to their progress file. It checks the new file first and refuses it if anything would be lost.
- **Backups:** the friend's progress file is copied to `Unlocks.save.before-coop` and `Unlocks.save.before-last-run`, in `%USERPROFILE%\AppData\LocalLow\Crux Games\Combolands`. To go back, close the game and rename one to `Unlocks.save`.
- **Achievements:** the friend's game trusts the host's result. A host with an altered copy could give a friend experience, unlocks and achievements they didn't earn, and Steam achievements can't be taken back with a backup.

## Known limits

- A game update can break the mod. It then usually turns itself off and says so in `BepInEx\LogOutput.log`.
- If the host closes the game before a friend who dropped out is back, the friend loses that run's experience.
- Co-op doesn't count towards the friend's tasks that unlock new guilds, such as gold earned.
- The friend's end screen has no milestone photos.
- During the shop, the friend's score box still shows the milestone that just ended.

## Building it

You need the game with BepInEx installed, and the [.NET SDK](https://dotnet.microsoft.com/download). No game files are included here.

- `build.ps1 -Game "<game folder>"` builds the mod and copies it into the game. Close the game first. To leave out `-Game`, put the folder's path in a file named `game-path.txt` next to the script.
- `pack.ps1` makes the zip.
- `selftest.ps1` plays two hidden copies of the game against each other, with their saves redirected. `-Full` plays whole runs, `-Drops` has the friend leave, crash and rejoin, and `-Pictures` takes screenshots. Give `-Game` a separate copy of the game folder.

Built for Combolands v1.1e, Steam build 27651323.

## License

The mod's own code is under the [MIT license](LICENSE). That doesn't cover Combolands, which belongs to its makers, or BepInEx, which has its own license.

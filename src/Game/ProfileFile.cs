using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IO;
using Progression;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // The only code in the mod that changes a player's progress file. The game's own saving is off
    // for a guest, so this runs once for each finished run. The new file is written beside the old
    // one, read back and checked, and only then swapped in, so a crash or a full disk leaves the
    // old file as it was.
    static class ProfileFile
    {
        const string Name = "Unlocks.save";

        static string _lastRun = "";

        // The last co-op run that was added, kept in a small file of its own.
        public static string LastRun(string folder)
        {
            string file = Path.Combine(folder, Name + ".last-coop-run");
            try { if (_lastRun == "" && File.Exists(file)) _lastRun = File.ReadAllText(file); }
            catch (IOException) { }
            return _lastRun;
        }

        public static void SetLastRun(string folder, string id)
        {
            _lastRun = id;
            // The progress is saved by now, so failing to write this down must not look like an error.
            try { File.WriteAllText(Path.Combine(folder, Name + ".last-coop-run"), id); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Throws if the player has a progress file that can't be read.
        public static void Check(string folder)
        {
            string file = Path.Combine(folder, Name);
            if (File.Exists(file)) Read(file);
        }

        // The game's own reader leaves a damaged file open.
        static SerializedUnlockState Read(string file)
        {
            var saved = Packed.Unpack<SerializedUnlockState>(File.ReadAllText(file));
            if (saved == null || saved.GuildUnlockStates == null || saved.GuildUnlockStates.Count == 0) throw new InvalidDataException("the progress file is damaged");
            return saved;
        }

        // Throws, with the file untouched, when anything at all looks wrong.
        public static void Save(string folder, UnlockState profile)
        {
            string file = Path.Combine(folder, Name), draft = file + ".coop-new";
            string wanted = JsonUtility.ToJson(StateSerializer.CreateSerializedUnlockState(profile));
            try
            {
                Directory.CreateDirectory(folder);
                if (!IOManager<SerializedUnlockState>.SaveFile(folder, Name + ".coop-new", JsonUtility.FromJson<SerializedUnlockState>(wanted)))
                    throw new IOException("the new progress file could not be written");
                var written = Read(draft);
                if (JsonUtility.ToJson(written) != wanted) throw new InvalidDataException("the new progress file did not read back the same");
                if (!File.Exists(file)) { File.Move(draft, file); return; }

                string lost = Lost(Read(file), written);
                if (lost != null) throw new InvalidDataException("the new progress file would lose " + lost);
                // The first copy is from before any co-op and is never replaced.
                if (!File.Exists(file + ".before-coop")) File.Copy(file, file + ".before-coop");
                File.Replace(draft, file, file + ".before-last-run");
            }
            finally { if (File.Exists(draft)) File.Delete(draft); }
        }

        // A finished run can only add. Returns what is missing from the new progress, or null.
        static string Lost(SerializedUnlockState old, SerializedUnlockState now)
        {
            if (Missing(old.UnlockedBuildings, now.UnlockedBuildings) || Missing(old.AchievedBuildings, now.AchievedBuildings)) return "buildings";
            if (Missing(old.UnlockedHeirlooms, now.UnlockedHeirlooms) || Missing(old.AchievedHeirlooms, now.AchievedHeirlooms)) return "heirlooms";
            if (Missing(old.UnlockedCharacters, now.UnlockedCharacters) || Missing(old.AchievedCharacters, now.AchievedCharacters)) return "characters";
            if (Missing(old.UnlockedMechanics, now.UnlockedMechanics)) return "mechanics";
            if (old.Victories.Count > now.Victories.Count || Missing(old.Victories, now.Victories)) return "wins";
            foreach (var a in old.GuildUnlockStates)
            {
                var b = now.GuildUnlockStates.FirstOrDefault(g => g.Guild == a.Guild);
                if (b == null || a.IsUnlocked && !b.IsUnlocked || b.TotalExp < a.TotalExp || b.CurrentLevel < a.CurrentLevel
                    || b.CurrentUnlockTargetValue < a.CurrentUnlockTargetValue || b.ToAddToUnlockTargetValue < a.ToAddToUnlockTargetValue)
                    return "progress in " + a.Guild;
            }
            if (now.RunsStarted < old.RunsStarted || now.RunsWon < old.RunsWon || now.GoldEarned < old.GoldEarned || now.BuildingsCreated < old.BuildingsCreated
                || now.BuildingsRemoved < old.BuildingsRemoved || now.BuildingsTransformed < old.BuildingsTransformed || now.ConsumablesUsed < old.ConsumablesUsed
                || now.HeirloomsEquipped < old.HeirloomsEquipped || old.HasPlayedOnce && !now.HasPlayedOnce) return "statistics";
            // An old demo file is converted as it loads, and its tutorials with it.
            if (old.IsFullGame && JsonUtility.ToJson(old.Tutorials) != JsonUtility.ToJson(now.Tutorials)) return "tutorials";
            return null;
        }

        static bool Missing<T>(List<T> old, List<T> now) { return old.Except(now).Any(); }
    }
}

using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Entities;
using GameState.Data;
using IO.GameState;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // What the host's shop and opened pack hold right now, for the guest to show.
    // Flat arrays, because Unity's JSON drops nested classes that come from a mod.
    [Serializable]
    sealed class ShopState
    {
        // The host is inside the shop, so things can be bought.
        public bool Open;
        // One entry for each thing on sale. Details is the pack's own data for a pack,
        // or the random target categories for a heirloom.
        public int[] Ids = new int[0];
        public bool[] Packs = new bool[0];
        public GameItemType[] Types = new GameItemType[0];
        public GameTag[] Tags = new GameTag[0];
        public int[] Prices = new int[0];
        public string[] Details = new string[0];
        public int RefreshCost;

        // A pack is open and waiting for a pick.
        public bool Picking;
        public GameItemType PickType;
        public int PicksLeft;
        public bool PackRerolled, PackPicked;
        public int[] PickIds = new int[0];
        public GameTag[] PickTags = new GameTag[0];
        public string[] PickDetails = new string[0];

        // Money, heirlooms and items. The map is left out.
        public SerializedGameState Supplies;
        public bool HeirloomPanel, ConsumablePanel;

        public bool IsValid
        {
            get
            {
                int n = Ids.Length, p = PickIds.Length;
                return n <= 200 && p <= 200 && Packs.Length == n && Types.Length == n && Tags.Length == n && Prices.Length == n && Details.Length == n
                    && PickTags.Length == p && PickDetails.Length == p
                    && (!(Open || Picking) || Supplies != null && Supplies.Heirlooms != null && Supplies.Consumables != null);
            }
        }
    }

    // JSON squeezed into text that fits in one network message.
    static class Packed
    {
        const int MaxJsonBytes = 16 * 1024 * 1024;

        public static string Pack(string json)
        {
            var raw = Encoding.UTF8.GetBytes(json);
            using (var output = new MemoryStream())
            {
                using (var zip = new GZipStream(output, CompressionMode.Compress)) zip.Write(raw, 0, raw.Length);
                return Convert.ToBase64String(output.ToArray());
            }
        }

        public static T Unpack<T>(string text)
        {
            using (var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buffer = new byte[81920];
                int read;
                while ((read = zip.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    if (output.Length > MaxJsonBytes) throw new InvalidDataException("Data from the host is too large");
                }
                return JsonUtility.FromJson<T>(Encoding.UTF8.GetString(output.ToArray()));
            }
        }
    }
}

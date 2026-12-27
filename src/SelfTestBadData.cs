#if SELFTEST
using System;
using System.Collections;
using System.Collections.Generic;
using CombolandsCoop.Game;
using CombolandsCoop.Net;
using Entities;
using GameState;
using UnityEngine;

namespace CombolandsCoop
{
    // What a broken or deliberately changed copy could send. Neither game may change, stop or freeze.
    static partial class SelfTest
    {
        static bool _expectBad;

        static IEnumerator BadData(string me, string other, List<Message> messages)
        {
            Flag(me + ".baddataready");
            yield return Until(() => GameHooks.TurnFullyShown && Has(other + ".baddataready"));
            if (SteamManager.Initialized) Note((SteamLink.HideAddress() ? "PASS" : "FAIL") + " Steam accepted the relay-only setting");
            else Note("Steam isn't running here, so the relay-only setting wasn't tried");
            _expectBad = true;
            string before = Picture();
            Flag(me + ".badpicture", before);
            var random = new System.Random(1);
            foreach (int size in new[] { 0, 1, 2, 3, 40, 5000 })
            {
                var junk = new byte[size];
                random.NextBytes(junk);
                TcpLink.Current.Send(junk);
                if (size > 1) { junk[0] = Protocol.Version; junk[1] = (byte)messages[0].Kind; TcpLink.Current.Send(junk); }
            }
            foreach (var m in messages) TcpLink.Current.Send(Protocol.Write(m));
            Flag(me + ".badsent");
            yield return Until(() => Has(other + ".badsent"));
            yield return new WaitForSeconds(3f);
            yield return Until(() => GameHooks.TurnFullyShown);
            _expectBad = false;
            string after = Picture();
            Flag(me + ".badpicture2", after);
            Note((before == after ? "PASS" : "FAIL") + " nothing changed after bad data from the other copy");
        }


        static readonly string[] BadTexts = { "", "{}", "null", "[[[", "{\"Action\":5}", "AAAA", Convert.ToBase64String(new byte[300]) };

        static List<Message> BadForGuest()
        {
            var all = new List<Message>();
            var kinds = new[] { MessageKind.State, MessageKind.Shop, MessageKind.RunEnded, MessageKind.Points, MessageKind.Council, MessageKind.PlaceResult };
            foreach (var kind in kinds)
            {
                foreach (var text in BadTexts) if (kind != MessageKind.Points || text != "{}") all.Add(new Message { Kind = kind, Text = text, X = int.MaxValue, Y = int.MinValue });
                // Small to send, huge once unpacked.
                all.Add(new Message { Kind = kind, Text = Packed.Pack(new string(' ', 40 * 1024 * 1024)) });
            }
            foreach (var kind in new[] { MessageKind.State, MessageKind.RunEnded })
                foreach (var text in new[] { "{}", "null" }) all.Add(new Message { Kind = kind, Text = Packed.Pack(text) });
            all.Add(new Message { Kind = MessageKind.PlaceResult, Text = GameTag.WheatField.ToString(), X = int.MaxValue, Y = -5 });
            all.Add(new Message { Kind = MessageKind.RunEnded, Text = Packed.Pack(JsonUtility.ToJson(new RunResult { Id = "bad", Won = true, Milestones = new CitySize[1], Scores = new[] { int.MaxValue } })) });
            foreach (var change in new Action<HostState>[]
            {
                s => s.City.HeirloomSlotCount = int.MaxValue, s => s.City.ConsumableSlotCount = int.MaxValue,
                s => s.City.Width = s.City.Height = 100000, s => s.City.Map = null, s => s.GuestExtras = new GameTag[9]
            })
            {
                var state = HostState.Capture(GameHooks.OwnHand, new Hand());
                change(state);
                all.Add(new Message { Kind = MessageKind.State, Text = state.Pack() });
            }
            all.Add(new Message { Kind = MessageKind.Refused, Text = new string('x', 400000) });
            return all;
        }

        static List<Message> BadForHost()
        {
            var all = new List<Message>();
            foreach (var kind in new[] { MessageKind.ItemRequest, MessageKind.PlaceRequest, MessageKind.ShopRequest, MessageKind.RunSaved })
                foreach (var text in BadTexts) all.Add(new Message { Kind = kind, Text = text, X = int.MaxValue, Y = int.MinValue });
            foreach (int n in new[] { -1, 9999, int.MaxValue, int.MinValue })
            {
                foreach (var tag in new[] { GameHooks.OwnHand.Buildings[0], GameTag.None, (GameTag)987654 })
                {
                    all.Add(new Message { Kind = MessageKind.PlaceRequest, Text = tag.ToString(), X = n, Y = n });
                    foreach (var action in new[] { "remove", "use", "sell", "sellheirloom", "enough", "other" })
                        all.Add(new Message { Kind = MessageKind.ItemRequest, Text = JsonUtility.ToJson(new ItemAsk { Action = action, Slot = n, Tag = tag, X = n, Y = n, X2 = n, Y2 = n }) });
                }
                foreach (var action in new[] { "buy", "pick", "reroll", "council", "rerollcouncil" }) all.Add(new Message { Kind = MessageKind.ShopRequest, Text = action, X = n });
            }
            all.Add(new Message { Kind = MessageKind.ItemRequest, Text = JsonUtility.ToJson(new ItemAsk { Action = "dismiss", Tag = (GameTag)987654 }) });
            // Kinds that only a host may send.
            all.Add(new Message { Kind = MessageKind.State, Text = "" });
            all.Add(new Message { Kind = MessageKind.RunEnded, Text = Packed.Pack("{}") });
            return all;
        }
    }
}
#endif

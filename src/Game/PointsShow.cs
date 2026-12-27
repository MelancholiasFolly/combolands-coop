using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DG.Tweening;
using Entities;
using Audio;
using GameState;
using HarmonyLib;
using Library;
using UI;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // One thing that popped up while the host's game added up a turn.
    // Flat arrays, because Unity's JSON drops nested classes that come from a mod.
    [Serializable]
    sealed class PointsShown
    {
        public const int Points = 0, Supply = 1, Total = 2;
        public int What;
        // Where the number appears. For a heirloom, which one, as every screen has its own layout.
        public float AtX, AtY;
        public GameTag AtItem;
        // The points added together there, with where each came from.
        public long Sum;
        public long[] Amounts = new long[0];
        public float[] X = new float[0], Y = new float[0];
        public GameTag[] Items = new GameTag[0];
        public float Multiplier = 1f;
        public NumberObjectType Type;
        // How fast the host's game is running: seconds for each second of animation.
        public float Pace = 1f;
        // Enough buildings are scoring for the tower to rise.
        public bool Tower;
        public float Enchant;

        public bool IsValid
        {
            get
            {
                int n = Amounts.Length;
                return n <= 5000 && X.Length == n && Y.Length == n && Items.Length == n && Pace > 0f && Pace < 10f && !float.IsNaN(AtX + AtY + Multiplier + Enchant);
            }
        }
    }

    // The points counting up at the end of a turn. The host's game reports each number as it
    // appears, and the guest draws the same ones. The guest's real numbers still come only
    // from the host's next state, so nothing here can make the two games disagree.
    static class PointsShow
    {
        static FieldInfo _origin, _prefab, _enough, _projection, _projectionText, _scoreText;

        static CoopSession Session { get { return GameHooks.Session; } }
        static bool Hosting { get { return Session != null && Session.InSession && !Session.IsGuest; } }

        public static void Install(Harmony harmony)
        {
            _origin = GameHooks.Field(typeof(PointsScorer), "_origin");
            _prefab = GameHooks.Field(typeof(PointsScorer), "_numberObjectRendererPrefab");
            _enough = GameHooks.Field(typeof(TowerAppearanceAnim), "_sufficientTriggers");
            _projection = GameHooks.Field(typeof(ScorePanel), "_projectionValue");
            _projectionText = GameHooks.Field(typeof(ScorePanel), "_projectionText");
            _scoreText = GameHooks.Field(typeof(ScorePanel), "_scoreText");
            harmony.Patch(GameHooks.Method(typeof(PointsScorer), "ExecuteScoring"), new HarmonyMethod(typeof(PointsShow), nameof(BeforeScoring)));
            // Afterwards, because the game may change the amount on the way.
            harmony.Patch(GameHooks.Method(typeof(SpecialResourceScorer), "Execute"), null, new HarmonyMethod(typeof(PointsShow), nameof(AfterSupply)));
            harmony.Patch(GameHooks.Method(typeof(ScorePanel), "AddProjectedValueToScore"), new HarmonyMethod(typeof(PointsShow), nameof(BeforeTotal)));
        }

        // ---- Host

        static float Pace { get { return new TimeManager.ScaledDuration(1f).Time; } }

        static GameTag ItemOf(GamePiece piece) { return piece is ItemHeirloom ? piece.Tag : GameTag.None; }

        static void BeforeScoring(PointsScorer __instance, bool onlyScoreSelf, NumberObject[] pointSources, float originMultiplier)
        {
            if (!Hosting) return;
            var origin = (GamePiece)_origin.GetValue(__instance);
            var from = onlyScoreSelf || MonoSingleton<MilestoneManager>.Instance.IsEndlessMode ? new NumberObject[0] : pointSources.Where(p => p.Amount != 0 && p.Source).ToArray();
            Session.HostShowed(new PointsShown
            {
                What = PointsShown.Points,
                AtX = origin.PointsPos.x, AtY = origin.PointsPos.y, AtItem = ItemOf(origin),
                Sum = pointSources.Sum(p => p.Amount),
                Amounts = from.Select(p => p.Amount).ToArray(),
                X = from.Select(p => p.Source.PointsPos.x).ToArray(),
                Y = from.Select(p => p.Source.PointsPos.y).ToArray(),
                Items = from.Select(p => ItemOf(p.Source)).ToArray(),
                Multiplier = originMultiplier,
                Pace = Pace,
                Tower = (bool)_enough.GetValue(MonoSingleton<ScorePanel>.Instance.TowerAnim)
            });
        }

        static void AfterSupply(NumberObject source, Vector3 pos)
        {
            if (!Hosting) return;
            Session.HostShowed(new PointsShown { What = PointsShown.Supply, AtX = pos.x, AtY = pos.y, AtItem = ItemOf(source.Source), Sum = source.Amount, Type = source.NumberObjectType, Pace = Pace });
        }

        static void BeforeTotal()
        {
            if (Hosting) Session.HostShowed(new PointsShown { What = PointsShown.Total, Pace = Pace, Enchant = MonoSingleton<ScoreController>.Instance.Enchant });
        }

        // ---- Guest

        static readonly List<Coroutine> _running = new List<Coroutine>();
        static readonly List<NumberObjectRenderer> _numbers = new List<NumberObjectRenderer>();
        static ScorePanel _panel;

#if SELFTEST
        // Turns whose points counted up to exactly the host's score, and ones that didn't.
        public static int Shown, Matched, Missed;
        static bool _counted;
#endif

        static AudioController Sound { get { return SerializedMonoSingleton<AudioController>.Instance; } }

        public static void Show(PointsShown p)
        {
            if (!MonoSingleton<ScorePanel>.HasInstance || !MonoSingleton<MainCanvas>.HasInstance) return;
            var panel = MonoSingleton<ScorePanel>.Instance;
            if (!panel.isActiveAndEnabled) return;
            if (panel != _panel) { _panel = panel; _running.Clear(); _numbers.Clear();
#if SELFTEST
                _counted = false;
#endif
            }
#if SELFTEST
            Shown++;
#endif
            _running.Add(panel.StartCoroutine(p.What == PointsShown.Points ? Add(p) : p.What == PointsShown.Supply ? Supply(p) : Total(p)));
        }

        // The host's next state has the final numbers, so drop whatever is still moving.
        public static void Stop(long score)
        {
            if (!_panel) return;
#if SELFTEST
            if (_counted || _panel.HasAnyProjectedScore) { if (_counted && MonoSingleton<ScoreController>.Instance.Score == score) Matched++; else Missed++; }
            _counted = false;
#endif
            foreach (var c in _running) if (c != null) _panel.StopCoroutine(c);
            _running.Clear();
            foreach (var n in _numbers.ToArray()) Remove(n);
            _numbers.Clear();
            if (_panel.HasAnyProjectedScore)
            {
                ((Component)_projectionText.GetValue(_panel)).transform.DOKill(true);
                _panel.ResetProjectionValue();
            }
        }

        static NumberObjectRenderer Number(Vector3 at)
        {
            var prefab = (NumberObjectRenderer)_prefab.GetValue(MonoSingleton<ScoreController>.Instance.PointsScorerPrefab);
            var number = UnityEngine.Object.Instantiate(prefab, at, Quaternion.identity, MonoSingleton<MainCanvas>.Instance.transform);
            _numbers.Add(number);
            return number;
        }

        static void Remove(NumberObjectRenderer number)
        {
            _numbers.Remove(number);
            if (!number) return;
            number.transform.DOKill();
            UnityEngine.Object.Destroy(number.gameObject);
        }

        static Vector3 Place(float x, float y, GameTag item)
        {
            var mine = item == GameTag.None ? null : MonoSingleton<ItemHeirloomController>.Instance.GetItemWithTagEquipped(item);
            return mine ? mine.PointsPos : new Vector3(x, y);
        }

        // A length that lasts as long as on the host, whatever speed this game is set to.
        static TimeManager.ScaledDuration Long(float seconds, PointsShown p)
        {
            return new TimeManager.ScaledDuration(seconds * p.Pace / Pace);
        }

        // The same steps and lengths as the game's PointsScorer.
        static IEnumerator Add(PointsShown p)
        {
            _enough.SetValue(_panel.TowerAnim, p.Tower);
            var at = Place(p.AtX, p.AtY, p.AtItem);
            var tally = Number(at);
            tally.InitBlank();
            if (p.Amounts.Length > 0)
            {
                for (int i = 0; i < p.Amounts.Length; i++)
                {
                    var part = new NumberObject(null, p.Amounts[i]);
                    var number = Number(Place(p.X[i], p.Y[i], p.Items[i]));
                    number.Init(part).MoveTo(at, Long(0.2f, p), Ease.InOutSine, Long(0.3f, p), () => Remove(number)).ShowAmount(part, Long(0.3f, p), Color.cyan);
                    Sound.PlaySound(Sound.AddPoints);
                    yield return new WaitForSeconds(0.5f * p.Pace / p.Amounts.Length);
                }
                yield return new WaitForSeconds(0.5f * p.Pace);
            }
            long sum = p.Sum;
            tally.ShowAmount(new NumberObject(null, sum), Long(0.3f, p), Color.yellow, true);
            Sound.PlaySound(Sound.AddPoints);
            yield return new WaitForSeconds(0.3f * p.Pace);
            if (!Mathf.Approximately(p.Multiplier, 1f))
            {
                tally.ShowMultiplier(p.Multiplier, Long(0.4f, p));
                Sound.PlaySound(Sound.MultPoints);
                yield return new WaitForSeconds(0.4f * p.Pace);
                tally.MergeMultiplier(sum, p.Multiplier, 0.2f * p.Pace);
                sum = (long)Math.Round((float)sum * p.Multiplier);
                yield return new WaitForSeconds(0.3f * p.Pace);
            }
            tally.MoveTo(_panel.ProjectionPos, Long(0.3f, p));
            yield return new WaitForSeconds(0.3f * p.Pace);
            _panel.AddToProjectionValue(sum);
            Sound.PlaySound(Sound.AccumulatePoints);
            Remove(tally);
        }

        static IEnumerator Supply(PointsShown p)
        {
            var number = Number(Place(p.AtX, p.AtY, p.AtItem));
            var amount = new NumberObject(null, p.Sum, p.Type);
            number.Init(amount);
            number.ShowAmount(amount, Long(0.35f, p), p.Type == NumberObjectType.Removes ? Color.red : p.Type == NumberObjectType.Rerolls ? Color.green
                : p.Type == NumberObjectType.Dismisses ? Color.cyan : p.Type == NumberObjectType.Gold ? Color.yellow : new Color(0.8f, 0.2f, 1f));
            yield return new WaitForSeconds(0.35f * p.Pace);
            Remove(number);
        }

        // The sum so far goes into the score.
        static IEnumerator Total(PointsShown p)
        {
            var text = (TMPro.TextMeshProUGUI)_projectionText.GetValue(_panel);
            var score = (TMPro.TextMeshProUGUI)_scoreText.GetValue(_panel);
            if (p.Enchant > 0f)
            {
                yield return new WaitForSeconds(0.5f * p.Pace);
                long more = (long)Math.Round((float)(long)_projection.GetValue(_panel) * (p.Enchant + 1f));
                _projection.SetValue(_panel, more);
                text.text = ScorePanel.PrettyPrintScore(more, true);
                text.transform.DOPunchScale(Vector3.one * 0.5f, 0.2f * p.Pace);
                yield return new WaitForSeconds(0.75f);
            }
            text.transform.DOMove(score.transform.position, 0.1f).SetEase(Ease.InOutSine);
            yield return new WaitForSeconds(0.1f);
            GameHooks.ShowScore(MonoSingleton<ScoreController>.Instance.Score + (long)_projection.GetValue(_panel));
            score.transform.DOPunchScale(Vector3.one * 0.5f, 0.1f).OnComplete(() => score.transform.localScale = Vector3.one);
            _panel.ResetProjectionValue();
#if SELFTEST
            _counted = true;
#endif
        }
    }
}

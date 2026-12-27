using System.Linq;
using Entities;

namespace CombolandsCoop.Game
{
    // The buildings one player can pick from this week.
    sealed class Hand
    {
        public GameTag[] Buildings = new GameTag[0];
        // The drawback attached to each building at higher ranks, or None.
        public GameTag[] Extras = new GameTag[0];

        public bool IsValid
        {
            get { return Buildings != null && Extras != null && Buildings.Length == Extras.Length; }
        }

        public bool SameAs(Hand other)
        {
            return other != null && Buildings.SequenceEqual(other.Buildings) && Extras.SequenceEqual(other.Extras);
        }

        public override string ToString()
        {
            return string.Join(" ", Buildings.Zip(Extras, (b, e) => e == GameTag.None ? b.ToString() : b + "(" + e + ")"));
        }
    }
}
using UnityEngine;

/// <summary>Special-power cards the player can find in cabinets. Add new cards here.</summary>
public enum CardType { Fortify, Escape, FightBack, Decoy, Flashbang, CarKey, GarageRemote }

public static class CardInfo
{
    public static string Name(CardType t)
    {
        switch (t)
        {
            case CardType.Fortify: return "FORTIFY";
            case CardType.Escape: return "ESCAPE";
            case CardType.FightBack: return "FIGHT BACK";
            case CardType.Decoy: return "DECOY";
            case CardType.Flashbang: return "FLASHBANG";
            case CardType.CarKey: return "CAR KEY";
            case CardType.GarageRemote: return "GARAGE REMOTE";
            default: return t.ToString().ToUpper();
        }
    }

    public static string Description(CardType t)
    {
        switch (t)
        {
            case CardType.Fortify: return "the clown searches your hiding spot much slower";
            case CardType.Escape: return "a random exit opens when the clown arrives; Q = run to it and survive the round, but the clown rushes you at double speed";
            case CardType.FightBack: return "if the clown finds you, you have a 50% chance to beat him and survive the round";
            case CardType.Decoy: return "F at an unchecked hiding spot places it; hide, press F and the clown goes there (only if he has not searched it yet)";
            case CardType.Flashbang: return "G when hidden and the clown is close: he is blinded and you run to another spot; the spot you left counts as searched";
            case CardType.CarKey: return "leave it in the garage car (E, only before the clown comes). With the remote too, you drive away and survive the round";
            case CardType.GarageRemote: return "leave it in the garage car (E, only before the clown comes). With the key too, you drive away and survive the round";
            default: return "";
        }
    }

    public static Color Tint(CardType t)
    {
        switch (t)
        {
            case CardType.Fortify: return new Color(0.45f, 0.8f, 1f);
            case CardType.Escape: return new Color(1f, 0.65f, 0.25f);
            case CardType.FightBack: return new Color(1f, 0.4f, 0.4f);
            case CardType.Decoy: return new Color(0.75f, 0.95f, 0.45f);
            case CardType.Flashbang: return new Color(1f, 0.98f, 0.6f);
            case CardType.CarKey: return new Color(0.75f, 0.85f, 1f);
            case CardType.GarageRemote: return new Color(0.75f, 0.55f, 1f);
            default: return Color.white;
        }
    }
}

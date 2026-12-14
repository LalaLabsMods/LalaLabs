using System.Text.Json;
using System.Numerics;
using LalaTrainer.Core;

namespace LalaLabs;

// Append new equipment to preserve existing saved numeric selections.
internal enum BotHat { None, Beanie, Wizard, Goggles, Party, TopHat, Flowers, CatEars, Crown, Sprout, Star, Heart, Orb, PuppyEars, SleepCap, FrogHat, Halo, LittleHorns, CrabHat, Beret, PaperBoat, StrawSunhat, PilotCap, HeadRibbon, MooglePom, ChocoboChick, SprigganHood, FatCatCap, GreatSerpent, CarbuncleEars, BlackMageHat, RedMageHat, WhiteMageHood, TonberryHood, MandragoraSprout, AetheryteCrown, SantaHat, ReindeerAntlers, ElfHat, HollyCrown, PuddingHat, ChristmasTreeHat }
internal enum BotAccessory { None, Headphones, BowTie, Glasses, Necktie, Bandana, LabCoat, Medal, PocketFlower, HeartCheeks, Freckles, Moustache, Monocle, Sunglasses, FaceMask, TinyWings, DogCollar, CheekPlaster, Neckerchief, MessengerBag, HeartBadge, SafetyVest, Capelet, Camera, Lifebuoy, HeartGlasses, Apron, DetectiveBadge, FlowerLei, ChestDisplay, NamazuBell, PostmoogleSatchel, TonberryLantern, AdventurerPlate, JobStone, MeteorBadge, DalamudPendant, CarbuncleJewel, MoogleWings, FatCatScarf, QuestBadge, LimitBreakDisplay, WinterScarf, JingleBellCollar, PresentBow, SantaCapelet, CandyCanePin, StockingSatchel, GingerbreadBadge, FestiveLights }
internal sealed record BotAppearance(BotHat Hat = BotHat.None, BotAccessory Accessory = BotAccessory.None, int HatColour = 0, int AccessoryColour = 0, bool HideSideFins = false,
    int ScreenColour = 0, int HeadColour = 0, int BodyColour = 0, bool MatchHeadAndBody = true)
{
    internal BotAppearance WithCasingColour(bool head, int colour) => MatchHeadAndBody
        ? this with { HeadColour = BotEquipmentPalette.Valid(colour), BodyColour = BotEquipmentPalette.Valid(colour) }
        : head ? this with { HeadColour = BotEquipmentPalette.Valid(colour) } : this with { BodyColour = BotEquipmentPalette.Valid(colour) };
    internal static readonly string[] HatNames = ["None", "Beanie", "Wizard hat", "Lab goggles", "Party hat", "Mini top hat", "Flower crown", "Cat ears", "Tiny crown", "Sprout", "Star", "Heart", "Orb antenna", "Puppy ears", "Sleep cap", "Frog hat", "Halo", "Little horns", "Crab hat", "Beret", "Paper boat hat", "Straw sunhat", "Pilot cap", "Head ribbon", "Moogle pom", "Chocobo chick", "Spriggan hood", "Fat Cat cap", "Great Serpent topper", "Carbuncle ears", "Black Mage hat", "Red Mage hat", "White Mage hood", "Tonberry hood", "Mandragora sprout", "Aetheryte crown", "Santa hat", "Reindeer antlers", "Elf hat", "Holly crown", "Pudding hat", "Christmas tree hat"];
    internal static readonly string[] AccessoryNames = ["None", "Headphones", "Bow tie", "Glasses", "Necktie", "Bandana", "Lab coat", "Medal", "Pocket flower", "Heart cheeks", "Freckles", "Moustache", "Monocle", "Sunglasses", "Face mask", "Tiny wings", "Dog collar", "Cheek plaster", "Neckerchief", "Messenger bag", "Heart badge", "Safety vest", "Capelet", "Camera", "Lifebuoy", "Heart-shaped glasses", "Little apron", "Detective badge", "Flower lei", "Chest display", "Namazu bell", "Postmoogle satchel", "Tonberry lantern", "Adventurer’s guild plate", "Job stone pendant", "Meteor badge", "Dalamud pendant", "Carbuncle jewel", "Moogle wings", "Fat Cat scarf", "Quest marker badge", "Limit Break display", "Winter scarf", "Jingle-bell collar", "Present bow", "Santa capelet", "Candy cane pin", "Stocking satchel", "Gingerbread badge", "Festive lights"];
    internal const int GridSlots = 56;
    internal (float Scale, float CenterY) CompactLayout(Vector2 available, float uiScale)
    {
        // Use each silhouette's actual top rather than reserving wizard-hat space for every item.
        var top = Hat switch
        {
            BotHat.Beanie => 5f,
            BotHat.Wizard => -14f,
            BotHat.Goggles => 10f,
            BotHat.Party => -15f,
            BotHat.TopHat => 0f,
            BotHat.Flowers => 15f,
            BotHat.CatEars => 14f,
            BotHat.PuppyEars => 18f,
            BotHat.SleepCap => -6f,
            BotHat.FrogHat => 3f,
            BotHat.Halo => 0f,
            BotHat.LittleHorns => 10f,
            BotHat.CrabHat => 3f,
            BotHat.Beret => 6f,
            BotHat.PaperBoat => 0f,
            BotHat.StrawSunhat => 5f,
            BotHat.PilotCap => 11f,
            BotHat.HeadRibbon => 19f,
            BotHat.Crown => 3f,
            BotHat.Sprout => 4f,
            BotHat.Star or BotHat.Heart => 2f,
            BotHat.Orb => -6f,
            BotHat.MooglePom => -14f,
            BotHat.ChocoboChick => -12f,
            BotHat.SprigganHood => -14f,
            BotHat.FatCatCap => -6f,
            BotHat.GreatSerpent => -3f,
            BotHat.CarbuncleEars => -8f,
            BotHat.BlackMageHat => -14f,
            BotHat.RedMageHat => -16f,
            BotHat.WhiteMageHood => 1f,
            BotHat.TonberryHood => 6f,
            BotHat.MandragoraSprout => -10f,
            BotHat.AetheryteCrown => -10f,
            BotHat.SantaHat => -6f,
            BotHat.ReindeerAntlers => -14f,
            BotHat.ElfHat => -10f,
            BotHat.HollyCrown => 9f,
            BotHat.PuddingHat => -10f,
            BotHat.ChristmasTreeHat => -14f,
            _ => Accessory == BotAccessory.Headphones ? 12f : 22f,
        };
        var bottom = Accessory switch
        {
            BotAccessory.Medal or BotAccessory.Lifebuoy => 130f,
            BotAccessory.Camera or BotAccessory.Apron => 127f,
            BotAccessory.NamazuBell or BotAccessory.PostmoogleSatchel => 131f,
            BotAccessory.FatCatScarf => 136f,
            BotAccessory.TonberryLantern => 133f,
            BotAccessory.WinterScarf => 144f,
            BotAccessory.StockingSatchel => 141f,
            BotAccessory.CandyCanePin => 128f,
            BotAccessory.GingerbreadBadge => 135f,
            BotAccessory.PresentBow => 138f,
            _ => 124f,
        };
        var height = bottom - top + 8; // Bobbing motion plus breathing room at both edges.
        var width = Hat is BotHat.CarbuncleEars or BotHat.RedMageHat ? 158f : 135f;
        return (MathF.Min(.62f * uiScale, MathF.Min(available.X / width, available.Y / height)), (top + bottom) / 2);
    }
    internal static BotAppearance Load(string path)
    {
        if (!File.Exists(path)) return new();
        var saved = JsonSerializer.Deserialize<BotAppearance>(File.ReadAllText(path));
        return saved is null ? new() : new(Enum.IsDefined(saved.Hat) ? saved.Hat : BotHat.None,
            Enum.IsDefined(saved.Accessory) ? saved.Accessory : BotAccessory.None,
            BotEquipmentPalette.Valid(saved.HatColour), BotEquipmentPalette.Valid(saved.AccessoryColour), saved.HideSideFins,
            BotEquipmentPalette.Valid(saved.ScreenColour), BotEquipmentPalette.Valid(saved.HeadColour),
            BotEquipmentPalette.Valid(saved.MatchHeadAndBody ? saved.HeadColour : saved.BodyColour), saved.MatchHeadAndBody);
    }
    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Storage.AtomicText(path, JsonSerializer.Serialize(this));
    }
}

internal static class BotEquipmentPalette
{
    internal static Vector4 CasingTint(Vector4 original, int choice)
    {
        choice = Valid(choice);
        if (choice == 0) return original;
        var target = Choices[choice].Colour;
        var brightness = (original.X + original.Y + original.Z) / 3;
        var result = brightness < .6f ? target * (brightness / .6f)
            : Vector4.Lerp(target, Vector4.One, Math.Clamp((brightness - .6f) * 1.5f, 0, .7f));
        result.W = original.W;
        return result;
    }
    internal static readonly (string Name, Vector4 Colour)[] Choices =
    [
        ("Original", new(.60f, .73f, .84f, 1)), ("Mint", new(.47f, .84f, .68f, 1)),
        ("Glacier", new(.47f, .73f, .94f, 1)), ("Lilac", new(.72f, .56f, .91f, 1)),
        ("Rose", new(.94f, .58f, .73f, 1)), ("Coral", new(.97f, .47f, .42f, 1)),
        ("Gold", new(.97f, .75f, .29f, 1)), ("Peach", new(.98f, .69f, .48f, 1)),
        ("Pearl", new(.86f, .90f, .94f, 1)), ("Charcoal", new(.30f, .36f, .43f, 1)),
        ("Ocean", new(.34f, .48f, .83f, 1)), ("Teal", new(.23f, .69f, .70f, 1)),
    ];
    internal static int Valid(int choice) => choice >= 0 && choice < Choices.Length ? choice : 0;
    internal static Vector4 Tint(Vector4 original, int choice)
    {
        choice = Valid(choice);
        if (choice == 0) return original;
        var target = Choices[choice].Colour;
        var brightness = (original.X + original.Y + original.Z) / 3;
        // Retain shading and neutral outlines, rather than flattening the accessory into a silhouette.
        if (Math.Max(original.X, Math.Max(original.Y, original.Z)) - Math.Min(original.X, Math.Min(original.Y, original.Z)) < .16f
            && brightness < .4f) return original;
        var colour = brightness < .6f ? target * Math.Max(.38f, brightness / .6f)
            : Vector4.Lerp(target, Vector4.One, Math.Clamp((brightness - .6f) * 1.5f, 0, .7f));
        colour.W = original.W;
        return colour;
    }
}

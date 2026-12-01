// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Commands;

public sealed record EmojiEntry(string Emoji, string Name, string Keywords);

/// <summary>A built-in list of common emoji with names and search keywords.</summary>
public static class EmojiCatalog
{
    // emoji|name|keywords
    private const string Data = """
        😀|grinning face|smile happy joy
        😃|grinning face with big eyes|smile happy joy
        😄|grinning face with smiling eyes|smile happy laugh
        😁|beaming face with smiling eyes|grin smile happy
        😆|grinning squinting face|laugh satisfied lol
        😅|grinning face with sweat|nervous relief phew
        🤣|rolling on the floor laughing|rofl lol laugh
        😂|face with tears of joy|lol laugh cry funny
        🙂|slightly smiling face|smile
        🙃|upside-down face|silly sarcasm
        😉|winking face|wink flirt
        😊|smiling face with smiling eyes|blush happy
        😇|smiling face with halo|angel innocent
        🥰|smiling face with hearts|love adore crush
        😍|smiling face with heart-eyes|love crush
        🤩|star-struck|starstruck wow amazing
        😘|face blowing a kiss|kiss love
        😗|kissing face|kiss
        😋|face savoring food|yum delicious tasty
        😛|face with tongue|tongue playful
        😜|winking face with tongue|crazy playful joke
        🤪|zany face|crazy goofy wild
        😝|squinting face with tongue|playful horrible taste
        🤑|money-mouth face|rich money dollar
        🤗|hugging face|hug
        🤭|face with hand over mouth|oops giggle
        🤫|shushing face|quiet shh secret
        🤔|thinking face|think hmm wonder
        🤐|zipper-mouth face|secret quiet sealed
        🤨|face with raised eyebrow|skeptical suspicious
        😐|neutral face|meh blank
        😑|expressionless face|blank meh
        😶|face without mouth|silent speechless
        😏|smirking face|smirk smug
        😒|unamused face|meh unhappy
        🙄|face with rolling eyes|eyeroll whatever
        😬|grimacing face|grimace awkward eek
        🤥|lying face|liar pinocchio
        😌|relieved face|relief calm
        😔|pensive face|sad dejected
        😪|sleepy face|tired sleep
        🤤|drooling face|drool
        😴|sleeping face|sleep zzz tired
        😷|face with medical mask|sick mask ill
        🤒|face with thermometer|sick ill fever
        🤕|face with head-bandage|hurt injury
        🤢|nauseated face|sick gross vomit
        🤮|face vomiting|sick puke
        🤧|sneezing face|sneeze sick cold
        🥵|hot face|heat sweating
        🥶|cold face|freezing ice
        🥴|woozy face|dizzy drunk
        😵|face with crossed-out eyes|dizzy dead
        🤯|exploding head|mind blown shocked
        🤠|cowboy hat face|cowboy
        🥳|partying face|party celebrate birthday
        😎|smiling face with sunglasses|cool sunglasses
        🤓|nerd face|nerd geek glasses
        🧐|face with monocle|curious inspect
        😕|confused face|confused puzzled
        😟|worried face|worry concern
        🙁|slightly frowning face|frown sad
        😮|face with open mouth|surprise wow
        😯|hushed face|surprised
        😲|astonished face|shocked amazed
        😳|flushed face|embarrassed blush
        🥺|pleading face|puppy eyes please
        😦|frowning face with open mouth|frown
        😧|anguished face|anguish
        😨|fearful face|scared fear
        😰|anxious face with sweat|nervous anxious
        😥|sad but relieved face|disappointed relief
        😢|crying face|cry sad tear
        😭|loudly crying face|sob cry sad
        😱|face screaming in fear|scream scared horror
        😖|confounded face|confused
        😣|persevering face|struggle
        😞|disappointed face|sad disappointed
        😓|downcast face with sweat|sweat hard work
        😩|weary face|tired weary
        😫|tired face|tired exhausted
        🥱|yawning face|yawn bored tired
        😤|face with steam from nose|triumph frustrated
        😡|enraged face|angry mad rage
        😠|angry face|angry mad
        🤬|face with symbols on mouth|swearing cursing angry
        😈|smiling face with horns|devil evil
        💀|skull|dead death dying
        💩|pile of poo|poop shit
        🤡|clown face|clown
        👻|ghost|halloween spooky boo
        👽|alien|ufo extraterrestrial
        🤖|robot|bot machine ai
        👋|waving hand|wave hello hi bye
        🤚|raised back of hand|hand stop
        ✋|raised hand|high five stop hand
        🖖|vulcan salute|spock star trek
        👌|ok hand|okay perfect
        🤌|pinched fingers|italian what
        ✌️|victory hand|peace two
        🤞|crossed fingers|luck hope
        🤟|love-you gesture|ily love you
        🤘|sign of the horns|rock metal
        🤙|call me hand|call shaka
        👈|backhand index pointing left|point left
        👉|backhand index pointing right|point right
        👆|backhand index pointing up|point up
        👇|backhand index pointing down|point down
        ☝️|index pointing up|point up one
        👍|thumbs up|like approve yes good +1
        👎|thumbs down|dislike disapprove no bad -1
        ✊|raised fist|fist power
        👊|oncoming fist|punch bump
        👏|clapping hands|clap applause bravo
        🙌|raising hands|hooray celebrate praise
        👐|open hands|hug
        🤲|palms up together|prayer cupped
        🤝|handshake|deal agreement
        🙏|folded hands|pray please thanks
        ✍️|writing hand|write
        💪|flexed biceps|strong muscle flex
        👀|eyes|look see watch
        🧠|brain|smart think mind
        ❤️|red heart|love like valentine
        🧡|orange heart|love
        💛|yellow heart|love friendship
        💚|green heart|love
        💙|blue heart|love
        💜|purple heart|love
        🖤|black heart|love dark
        🤍|white heart|love
        🤎|brown heart|love
        💔|broken heart|heartbreak sad breakup
        ❣️|heart exclamation|love
        💕|two hearts|love
        💞|revolving hearts|love
        💓|beating heart|love heartbeat
        💗|growing heart|love
        💖|sparkling heart|love
        💘|heart with arrow|cupid love
        💝|heart with ribbon|gift love valentine
        💯|hundred points|100 perfect score
        💢|anger symbol|angry
        💥|collision|boom explosion bang
        💫|dizzy|star
        💦|sweat droplets|water splash
        💨|dashing away|wind fast
        💬|speech balloon|chat comment message
        💤|zzz|sleep tired
        🐶|dog face|dog puppy pet
        🐱|cat face|cat kitten pet
        🐭|mouse face|mouse
        🐹|hamster|pet
        🐰|rabbit face|bunny rabbit
        🦊|fox|fox
        🐻|bear|bear
        🐼|panda|panda
        🐨|koala|koala
        🐯|tiger face|tiger cat
        🦁|lion|lion king
        🐮|cow face|cow moo
        🐷|pig face|pig oink
        🐸|frog|frog toad
        🐵|monkey face|monkey
        🙈|see-no-evil monkey|monkey shy
        🙉|hear-no-evil monkey|monkey
        🙊|speak-no-evil monkey|monkey secret
        🐔|chicken|chicken hen
        🐧|penguin|penguin
        🐦|bird|bird tweet
        🦆|duck|duck
        🦅|eagle|eagle bird
        🦉|owl|owl wise
        🐺|wolf|wolf
        🐴|horse face|horse
        🦄|unicorn|unicorn magic
        🐝|honeybee|bee insect
        🦋|butterfly|insect pretty
        🐌|snail|slow
        🐞|lady beetle|ladybug insect
        🐢|turtle|tortoise slow
        🐍|snake|snake python
        🐙|octopus|octopus
        🦀|crab|crab rust
        🐠|tropical fish|fish
        🐬|dolphin|dolphin
        🐳|spouting whale|whale
        🦈|shark|shark
        🐘|elephant|elephant
        🦒|giraffe|giraffe
        🐾|paw prints|paws pet
        🌸|cherry blossom|flower spring
        🌹|rose|flower love
        🌻|sunflower|flower
        🌲|evergreen tree|tree
        🌵|cactus|desert plant
        🍀|four leaf clover|luck lucky
        🍁|maple leaf|fall autumn canada
        🍎|red apple|apple fruit
        🍊|tangerine|orange fruit
        🍋|lemon|fruit sour
        🍌|banana|fruit
        🍉|watermelon|fruit summer
        🍇|grapes|fruit wine
        🍓|strawberry|fruit
        🍒|cherries|fruit
        🍑|peach|fruit
        🍍|pineapple|fruit
        🥑|avocado|fruit
        🍅|tomato|vegetable
        🥕|carrot|vegetable
        🌽|ear of corn|corn maize
        🌶️|hot pepper|spicy chili
        🥦|broccoli|vegetable
        🍞|bread|toast loaf
        🧀|cheese wedge|cheese
        🥚|egg|egg breakfast
        🍳|cooking|fried egg breakfast
        🥓|bacon|breakfast meat
        🍔|hamburger|burger food
        🍟|french fries|fries chips
        🍕|pizza|food slice
        🌭|hot dog|sausage
        🌮|taco|mexican
        🌯|burrito|mexican wrap
        🍝|spaghetti|pasta
        🍜|steaming bowl|ramen noodles
        🍣|sushi|japanese fish
        🍩|doughnut|donut sweet
        🍪|cookie|sweet biscuit
        🎂|birthday cake|cake party
        🍰|shortcake|cake dessert
        🍫|chocolate bar|chocolate sweet
        🍿|popcorn|movie snack
        🍦|soft ice cream|ice cream dessert
        ☕|hot beverage|coffee tea
        🍵|teacup without handle|tea green
        🍺|beer mug|beer drink
        🍻|clinking beer mugs|beers cheers
        🍷|wine glass|wine drink
        🥂|clinking glasses|cheers celebrate champagne
        🍸|cocktail glass|cocktail martini
        🥤|cup with straw|soda drink
        🌍|globe showing europe-africa|earth world
        🌎|globe showing americas|earth world
        🌏|globe showing asia-australia|earth world
        🔥|fire|lit hot flame
        ⭐|star|favorite
        🌟|glowing star|sparkle shine
        ✨|sparkles|shiny magic new
        ⚡|high voltage|lightning electric fast
        ☀️|sun|sunny weather
        🌙|crescent moon|night moon
        ☁️|cloud|weather
        🌧️|cloud with rain|rain weather
        ❄️|snowflake|snow cold winter
        🌈|rainbow|pride weather
        ☔|umbrella with rain drops|rain
        🎉|party popper|party celebrate tada congrats
        🎊|confetti ball|party celebrate
        🎁|wrapped gift|present birthday
        🎈|balloon|party birthday
        🏆|trophy|win award champion
        🥇|1st place medal|gold first winner
        ⚽|soccer ball|football sport
        🏀|basketball|sport
        🎮|video game|gaming controller
        🎲|game die|dice game
        🎯|direct hit|target bullseye
        🎵|musical note|music note
        🎶|musical notes|music song
        🎧|headphone|music headphones
        🎬|clapper board|movie film
        📷|camera|photo picture
        📱|mobile phone|phone cell smartphone
        💻|laptop|computer pc
        🖥️|desktop computer|computer monitor pc
        ⌨️|keyboard|typing
        🖱️|computer mouse|mouse click
        💾|floppy disk|save disk
        💡|light bulb|idea
        🔦|flashlight|torch light
        📚|books|library read study
        📖|open book|read book
        📝|memo|note write pencil
        ✏️|pencil|write edit
        📌|pushpin|pin
        📎|paperclip|attach clip
        ✂️|scissors|cut
        📅|calendar|date schedule
        📈|chart increasing|graph up growth
        📉|chart decreasing|graph down loss
        📊|bar chart|graph stats
        📋|clipboard|paste copy
        📁|file folder|folder directory
        📦|package|box delivery
        ✉️|envelope|email mail letter
        📧|e-mail|email mail
        🔒|locked|lock secure private
        🔓|unlocked|unlock open
        🔑|key|password lock
        🔨|hammer|tool build
        🔧|wrench|tool fix settings
        ⚙️|gear|settings cog
        🧪|test tube|science experiment test
        💊|pill|medicine drug
        💰|money bag|money rich dollar
        💵|dollar banknote|money cash
        💳|credit card|money payment
        ⏰|alarm clock|time wake
        ⌛|hourglass done|time wait
        🚀|rocket|launch ship space
        ✈️|airplane|plane travel flight
        🚗|automobile|car drive
        🚲|bicycle|bike cycle
        🏠|house|home
        🏢|office building|work office
        ✅|check mark button|done yes ok tick
        ✔️|check mark|done yes tick
        ❌|cross mark|no wrong delete x
        ❎|cross mark button|no x
        ❓|red question mark|question help
        ❗|red exclamation mark|exclamation important
        ⚠️|warning|caution alert
        🚫|prohibited|forbidden no ban
        ⛔|no entry|stop forbidden
        ♻️|recycling symbol|recycle green
        ➕|plus|add math
        ➖|minus|subtract math
        ✖️|multiply|times math
        ➗|divide|division math
        ♾️|infinity|forever
        ©️|copyright|copyright
        ®️|registered|trademark
        ™️|trade mark|trademark tm
        🔴|red circle|red dot
        🟢|green circle|green dot
        🔵|blue circle|blue dot
        ⬆️|up arrow|arrow up
        ⬇️|down arrow|arrow down
        ⬅️|left arrow|arrow left
        ➡️|right arrow|arrow right
        🔄|counterclockwise arrows button|refresh reload sync
        🔔|bell|notification alert
        🔕|bell with slash|mute silent
        🏁|chequered flag|finish race
        🚩|triangular flag|red flag
        🏳️‍🌈|rainbow flag|pride lgbt
        🇺🇸|flag united states|usa us america
        🇬🇧|flag united kingdom|uk britain england
        🇨🇦|flag canada|canada
        🇩🇪|flag germany|germany deutschland
        🇫🇷|flag france|france french
        🇮🇹|flag italy|italy italian
        🇪🇸|flag spain|spain spanish
        🇯🇵|flag japan|japan japanese
        🇨🇳|flag china|china chinese
        🇮🇳|flag india|india indian
        🇧🇷|flag brazil|brazil
        🇲🇽|flag mexico|mexico
        🇦🇺|flag australia|australia
        🇰🇷|flag south korea|korea korean
        """;

    public static IReadOnlyList<EmojiEntry> All { get; } = Parse();

    private static EmojiEntry[] Parse() =>
        Data.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|'))
            .Select(p => new EmojiEntry(p[0], p[1], p[2]))
            .ToArray();

    private static readonly char[] WordSeparators = [' ', '-'];

    /// <summary>Fuzzy-searches names and keywords, best first. An empty query returns the first <paramref name="max"/> entries.</summary>
    public static IEnumerable<EmojiEntry> Search(string query, int max = 20)
    {
        if (max <= 0) return [];
        query = query?.Trim() ?? "";
        if (query.Length == 0) return All.Take(max);

        return All
            .Select((e, i) => (Entry: e, Index: i, Score: ScoreEntry(query, e)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Index)
            .Take(max)
            .Select(x => x.Entry)
            .ToList();
    }

    private static int ScoreEntry(string query, EmojiEntry e)
    {
        int name = BestOf(query, e.Name);
        int keywords = BestOf(query, e.Keywords);
        // A name hit is worth a little more than an equally good keyword hit.
        return Math.Max(name > 0 ? name + 20 : 0, keywords);
    }

    private static int BestOf(string query, string text)
    {
        int best = FuzzyMatcher.Score(query, text);
        foreach (var word in text.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries))
            best = Math.Max(best, FuzzyMatcher.Score(query, word));
        return best;
    }
}

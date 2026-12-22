using System.IO;
using MyDesktopWife.Models;
using NAudio.Vorbis;
using NAudio.Wave;

namespace MyDesktopWife.Services;

public sealed class VoiceService : IDisposable
{
    private static readonly string[] SupportedExtensions = { ".wav", ".mp3", ".ogg" };

    // Exact 1-to-1 synced Vietnamese captions for every JP and EN voice file!
    private static readonly Dictionary<string, string> SyncedCaptions = new(StringComparer.OrdinalIgnoreCase)
    {
        // JP - Marian: Queen Default (costume-specific)
        ["JP/queen_chat/01_protect_everyone.mp3"]          = "Lần này, em nhất định sẽ bảo vệ tất cả mọi người.",
        ["JP/queen_chat/02_worried_okay.mp3"]              = "Chỉ huy đã lo cho em sao? Giờ em ổn rồi nhé ♥",
        ["JP/queen_chat/03_happy_again.mp3"]               = "Được gặp lại Chỉ huy, em thật sự rất hạnh phúc ♥",
        ["JP/queen_chat/04_keep_smiling.mp3"]              = "Em thích nụ cười của Chỉ huy lắm. Xin anh... hãy luôn mỉm cười nhé ♥",
        ["JP/queen_chat/05_first_place.mp3"]               = "Nơi đầu tiên em muốn quay về là đây, bên cạnh Chỉ huy — nơi em muốn bảo vệ đến cùng.",
        ["JP/queen_chat/06_love_you_queen.mp3"]            = "Em yêu Chỉ huy. Thật sự, từ tận đáy lòng ♥",

        // EN - Marian: Queen Default (real voice-actress WAVs — Second Affection)
        ["EN/queen_chat/01_protect_no_matter_what.wav"]    = "Dù có chuyện gì xảy ra, em cũng sẽ bảo vệ Chỉ huy.",
        ["EN/queen_chat/02_precious_things.wav"]           = "Có thật nhiều điều quý giá... em nhất định phải bảo vệ tất cả!",
        ["EN/queen_chat/03_miss_you_words.wav"]            = "Em nhớ Chỉ huy... nhớ nhiều hơn cả những gì lời nói diễn tả được ♥",
        ["EN/queen_chat/04_like_even_more.wav"]            = "Không ngờ em lại có thể thích Chỉ huy nhiều hơn thế này nữa đấy ♥",
        ["EN/queen_chat/05_heartfelt_gifts.wav"]           = "Em nhớ mọi người hay gửi cho em những món quà thật ấm áp... Cảm ơn Chỉ huy ♥",
        ["EN/queen_chat/06_keep_going.wav"]                = "Nhờ có Chỉ huy, em mới có thể tiếp tục vững bước ♥",

        // JP - Last Affection Wedding Dress (costume-specific)
        ["JP/last_affection_chat/01_wedding_dream.mp3"]    = "Mặc chiếc váy cưới này đứng bên Chỉ huy, cứ như một giấc mơ thành thật vậy ♥",
        ["JP/last_affection_chat/02_bouquet_stay.mp3"]     = "Bó hoa này chứa trọn tình cảm của em dành cho anh. Hãy mãi ở bên em nhé, Chỉ huy ♥",
        ["JP/last_affection_chat/03_shy_dress.mp3"]        = "Mặc bộ váy này em hơi ngại một chút... Chỉ huy thấy em mặc có đẹp không? ♥",
        ["JP/last_affection_chat/04_take_hand_vow.mp3"]    = "Nắm tay em nhé Chỉ huy. Từ hôm nay, em thề sẽ lấp đầy mỗi ngày bằng yêu thương và ấm áp ♥",
        ["JP/last_affection_chat/05_happiest_vow.mp3"]     = "Có một mái ấm để trở về bên Chỉ huy... chính là lời thề hạnh phúc nhất thế gian này ♥",
        ["JP/last_affection_chat/06_heart_flutter.mp3"]    = "Nhìn Chỉ huy mỉm cười trước mặt khiến lòng em ngập tràn hạnh phúc. Em yêu anh lắm ♥",

        // EN - Last Affection Wedding Dress (real voice-actress WAVs — First Affection sweet & warm)
        ["EN/last_affection_chat/01_like_more_than_flour.wav"] = "Em thích Chỉ huy nhiều lắm, thích hơn cả bột mì luôn ấy! ♥",
        ["EN/last_affection_chat/02_love_is_bigger.wav"]       = "Chỉ huy là tuyệt nhất! Tình cảm em dành cho anh còn lớn hơn cả bộ váy này nữa ♥",
        ["EN/last_affection_chat/03_all_space_in_heart.wav"]   = "Chỉ huy chiếm trọn cả trái tim em rồi đấy! ♥",
        ["EN/last_affection_chat/04_hug_fall_asleep.wav"]      = "Mỗi lần ôm chặt lấy Chỉ huy là em lại ngủ ngon lành luôn~ ♥",
        ["EN/last_affection_chat/05_feel_like_hug.wav"]        = "Mặc bộ đồ này khiến em có cảm giác như đang được Chỉ huy ôm vậy ♥",
        ["EN/last_affection_chat/06_so_cute_commander.wav"]    = "Chỉ huy dễ thương quá đi mất~ ♥",

        // EN - Guilty: Mighty Bunny (real voice-actress Brittany Lauda WAVs)
        ["EN/guilty_bunny_chat/01_outfit_nice.wav"]            = "Bộ đồ này cũng không quá... gò bó. Thật ra mặc khá thích đấy~",
        ["EN/guilty_bunny_chat/02_stay_still_counselor.wav"]   = "Em sẽ đứng yên... Cố vấn muốn làm gì cũng được hết nhé~ ♥",
        ["EN/guilty_bunny_chat/03_made_me_wear_this.wav"]      = "Chính anh bắt em mặc bộ này mà lại nỡ lơ em sao? Lại đây nắm tay em nào ♥",
        ["EN/guilty_bunny_chat/04_loosen_restraints.wav"]      = "Cố vấn ơi, em thấy hơi chật... Anh nới lỏng giúp em được không? Hay tháo hẳn ra luôn cũng được...",
        ["EN/guilty_bunny_chat/05_handle_me.wav"]              = "Anh thật sự nghĩ... mình có thể kiềm chế được em sao~?",
        ["EN/guilty_bunny_chat/06_hug_you_tight.wav"]          = "Em ôm chặt lấy anh một cái được không? ♥",

        // JP - Guilty: Mighty Bunny (official Mighty Bunny voicelines)
        ["JP/guilty_bunny_chat/01_bunny_position.mp3"]         = "Cố vấn thích kiểu tư thế này lắm đúng không... hihi ♥",
        ["JP/guilty_bunny_chat/02_handle_outfit.mp3"]          = "Anh nghĩ mình đủ sức kiềm chế em ngay cả khi mặc bộ đồ này sao...?",
        ["JP/guilty_bunny_chat/03_too_handsy.mp3"]             = "Đừng tưởng em đang bị trói mà anh muốn chạm vào đâu cũng được nhé...?",
        ["JP/guilty_bunny_chat/04_bunny_luck.mp3"]             = "Nghe nói thỏ con mang lại may mắn đấy... Em sẽ chia sẻ may mắn cho Cố vấn nhé ♥",
        ["JP/guilty_bunny_chat/05_hold_hand_wait.mp3"]         = "Nếu em ngoan ngoãn đứng yên thì anh sẽ nắm tay em đúng không...? Vậy em sẽ ngoan chờ anh~",
        ["JP/guilty_bunny_chat/06_do_anything.mp3"]            = "Vì Cố vấn, em sẵn sàng làm bất cứ điều gì... cứ gọi em bất cứ lúc nào nhé ♥",

        // JP - Chat (fallback)
        ["JP/chat/01_love_you.mp3"]          = "Chỉ huy, em thích anh nhiều lắm... thật sự rất nhiều ♥",
        ["JP/chat/02_smile.mp3"]             = "Em thích nụ cười của Chỉ huy lắm. Hãy luôn cười nhé ♥",
        ["JP/chat/03_waiting.mp3"]           = "Không sao đâu, em quen chờ rồi. Ở bên Chỉ huy em chẳng thấy cô đơn nữa~",
        ["JP/chat/04_protect_place.mp3"]     = "Nơi đầu tiên em muốn quay về chính là đây, bên cạnh Chỉ huy ♥",
        ["JP/chat/05_watching.mp3"]          = "Hihi, cứ thế này là lúc nào em cũng được ngắm Chỉ huy rồi!",

        // EN - Chat
        ["EN/chat/01_miss_you.wav"]          = "Em nhớ Chỉ huy... nhớ nhiều hơn cả những gì lời nói diễn tả được ♥",
        ["EN/chat/02_like_even_more.wav"]    = "Không ngờ em lại có thể thích Chỉ huy nhiều hơn nữa đấy ♥",
        ["EN/chat/03_heartfelt_gifts.wav"]   = "Em nhớ mọi người hay tặng em những món quà thật ấm áp... Cảm ơn Chỉ huy ♥",
        ["EN/chat/04_all_space_in_heart.wav"]= "Chỉ huy chiếm trọn cả trái tim em rồi đấy! ♥",
        ["EN/chat/05_hug_you_tight.wav"]     = "Mỗi lần ôm chặt Chỉ huy là em lại ngủ ngon lành luôn~ ♥",
        ["EN/chat/06_watch_you.wav"]         = "Hihi, em thích ngồi yên thế này vì lúc nào cũng ngắm được Chỉ huy!",

        // JP - Greeting
        ["JP/greeting/01_welcome.mp3"]       = "Mừng Chỉ huy quay lại! Gặp lại anh em vui lắm ♥",
        ["JP/greeting/02_protect.mp3"]       = "Lần này em nhất định sẽ bảo vệ Chỉ huy. Hôm nay em ở bên anh nhé ♥",
        ["JP/greeting/03_home.mp3"]          = "Ở cạnh Chỉ huy lúc nào lòng em cũng thấy thật ấm áp~",

        // EN - Greeting
        ["EN/greeting/01_protect_you.wav"]   = "Dù có chuyện gì xảy ra, em cũng sẽ bảo vệ Chỉ huy ♥",
        ["EN/greeting/02_touched_heart.wav"] = "Chỉ huy đã chạm tới trái tim em theo thật nhiều cách ♥",
        ["EN/greeting/03_joyous_times.wav"]  = "Nơi này làm em nhớ tới những khoảnh khắc thật hạnh phúc cùng mọi người~",

        // JP - Water Reminder
        ["JP/water/01_drink_water.mp3"]      = "Chỉ huy ơi, đến giờ uống nước rồi nhé~ 💧",
        ["JP/water/02_hydration.mp3"]        = "Nghỉ tay một chút rồi bổ sung nước đi nào Chỉ huy! 💧",
        ["JP/water/03_thirsty.mp3"]          = "Chỉ huy có khát không? Đừng làm quá sức, uống ngụm nước nhé 💧",
        ["JP/water/04_care.mp3"]             = "Vì em muốn Chỉ huy luôn khỏe mạnh nên hãy uống một cốc nước nha~ 💧",

        // EN - Water Reminder
        ["EN/water/01_sodas_drink.wav"]      = "Chỉ huy ơi, tủ lạnh đầy đồ uống rồi — uống ngụm nước cùng em nào! 💧",
        ["EN/water/02_open_up.wav"]          = "Nào Chỉ huy, há miệng ra uống một ngụm nước nào~ 💧",
        ["EN/water/03_waiting_fine.wav"]     = "Em chờ Chỉ huy uống xong một ngụm nước rồi làm tiếp nhé~ 💧",
        ["EN/water/04_keep_waiting.wav"]     = "Em vẫn ở đây đợi Chỉ huy nghỉ mắt và uống nước nha 💧"
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, string> _lastPlayedByKey = new(StringComparer.OrdinalIgnoreCase);

    private IWavePlayer? _outputDevice;
    private WaveStream? _activeReader;
    private WaveChannel32? _activeChannel;

    public string VoicesRootPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Voices");

    public static string GetChatCategoryForSkin(string? skinId)
    {
        if (string.Equals(skinId, "guilty_bunny_fb", StringComparison.OrdinalIgnoreCase))
        {
            return "guilty_bunny_chat";
        }
        if (string.Equals(skinId, "queen_cover", StringComparison.OrdinalIgnoreCase)
            || string.Equals(skinId, "queen_fb", StringComparison.OrdinalIgnoreCase))
        {
            return "queen_chat";
        }
        return "last_affection_chat";
    }

    public bool HasAudioInCategory(string category, AppConfig config)
    {
        var lang = string.Equals(config.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase) ? "EN" : "JP";
        var dir = Path.Combine(VoicesRootPath, lang, category);
        return Directory.Exists(dir) && Directory.EnumerateFiles(dir)
            .Any(f => SupportedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
    }

    public void UpdateLiveVolume(float volume)
    {
        lock (_sync)
        {
            if (_activeChannel != null)
            {
                _activeChannel.Volume = Math.Clamp(volume, 0f, 1f);
            }
        }
    }

    /// <summary>
    /// Picks a random voice file in the category, plays it (unless muted),
    /// and returns its exact synced caption text if mapped.
    /// </summary>
    public string? PlayRandom(string category, AppConfig config)
    {
        var lang = string.Equals(config.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase) ? "EN" : "JP";
        var dir = Path.Combine(VoicesRootPath, lang, category);
        if (!Directory.Exists(dir)) return null;

        var files = Directory.EnumerateFiles(dir)
            .Where(f => SupportedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0) return null;

        var key = $"{lang}:{category}";
        string chosen;
        if (files.Count == 1)
        {
            chosen = files[0];
        }
        else
        {
            _lastPlayedByKey.TryGetValue(key, out var last);
            var candidates = files.Where(f => !string.Equals(f, last, StringComparison.OrdinalIgnoreCase)).ToList();
            chosen = candidates[Random.Shared.Next(candidates.Count)];
        }

        _lastPlayedByKey[key] = chosen;

        if (!config.Muted && config.Volume > 0.01)
        {
            PlayFile(chosen, (float)Math.Clamp(config.Volume, 0.0, 1.0));
        }

        var mapKey = $"{lang}/{category}/{Path.GetFileName(chosen)}";
        return SyncedCaptions.TryGetValue(mapKey, out var caption) ? caption : null;
    }

    public void PlayFile(string filePath, float volume)
    {
        lock (_sync)
        {
            StopInternal();
            try
            {
                WaveStream reader;
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                if (ext == ".ogg")
                {
                    reader = new VorbisWaveReader(filePath);
                }
                else
                {
                    reader = new AudioFileReader(filePath);
                }

                var channel = new WaveChannel32(reader)
                {
                    Volume = Math.Clamp(volume, 0f, 1f),
                    PadWithZeroes = false
                };

                var waveOut = new WaveOutEvent();
                waveOut.Init(channel);
                waveOut.PlaybackStopped += (_, _) =>
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_outputDevice, waveOut))
                        {
                            StopInternal();
                        }
                    }
                };

                _activeReader = reader;
                _activeChannel = channel;
                _outputDevice = waveOut;
                waveOut.Play();
            }
            catch
            {
                StopInternal();
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        try
        {
            var dev = _outputDevice;
            _outputDevice = null;
            dev?.Stop();
            dev?.Dispose();
        }
        catch { }

        try
        {
            _activeChannel = null;
            var r = _activeReader;
            _activeReader = null;
            r?.Dispose();
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
    }
}

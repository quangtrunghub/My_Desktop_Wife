using System.IO;
using MyDesktopWife.Models;
using NAudio.Vorbis;
using NAudio.Wave;

namespace MyDesktopWife.Services;

public enum VoiceIntent
{
    Chat,
    Greeting,
    Water,
    Schedule
}

public readonly record struct VoicePlayResult(string? Caption, string? ExpressionAnim);

/// <summary>
/// Strictly per-character isolated voice service with shuffle-bag rotation and 1-to-1 synced expressions.
/// Directory layout: Assets/Voices/{marian|guilty|ade}/{JP|EN}/{category}/
/// A character NEVER falls back to or mixes audio from another character's folder.
/// </summary>
public sealed class VoiceService : IDisposable
{
    private static readonly string[] SupportedExtensions = { ".wav", ".mp3", ".ogg" };

    // Exact 1-to-1 synced Vietnamese captions keyed by "{characterId}/{JP|EN}/{category}/{file}"
    private static readonly Dictionary<string, string> SyncedCaptions = new(StringComparer.OrdinalIgnoreCase)
    {
        // ==================== MARIAN ====================
        // JP - Marian: Queen Default
        ["marian/JP/queen_chat/01_protect_everyone.mp3"]          = "Lần này, em nhất định sẽ bảo vệ tất cả mọi người.",
        ["marian/JP/queen_chat/02_worried_okay.mp3"]              = "Chỉ huy đã lo cho em sao? Giờ em ổn rồi nhé ♥",
        ["marian/JP/queen_chat/03_happy_again.mp3"]               = "Được gặp lại Chỉ huy, em thật sự rất hạnh phúc ♥",
        ["marian/JP/queen_chat/04_keep_smiling.mp3"]              = "Em thích nụ cười của Chỉ huy lắm. Xin anh... hãy luôn mỉm cười nhé ♥",
        ["marian/JP/queen_chat/05_first_place.mp3"]               = "Nơi đầu tiên em muốn quay về là đây, bên cạnh Chỉ huy — nơi em muốn bảo vệ đến cùng.",
        ["marian/JP/queen_chat/06_love_you_queen.mp3"]            = "Em yêu Chỉ huy. Thật sự, từ tận đáy lòng ♥",

        // EN - Marian: Queen Default (Kira Buckland WAVs)
        ["marian/EN/queen_chat/01_protect_no_matter_what.wav"]    = "Dù có chuyện gì xảy ra, em cũng sẽ bảo vệ Chỉ huy.",
        ["marian/EN/queen_chat/02_precious_things.wav"]           = "Có thật nhiều điều quý giá... em nhất định phải bảo vệ tất cả!",
        ["marian/EN/queen_chat/03_miss_you_words.wav"]            = "Em nhớ Chỉ huy... nhớ nhiều hơn cả những gì lời nói diễn tả được ♥",
        ["marian/EN/queen_chat/04_like_even_more.wav"]            = "Không ngờ em lại có thể thích Chỉ huy nhiều hơn thế này nữa đấy ♥",
        ["marian/EN/queen_chat/05_heartfelt_gifts.wav"]           = "Em nhớ mọi người hay gửi cho em những món quà thật ấm áp... Cảm ơn Chỉ huy ♥",
        ["marian/EN/queen_chat/06_keep_going.wav"]                = "Nhờ có Chỉ huy, em mới có thể tiếp tục vững bước ♥",

        // JP - Marian: Last Affection Wedding Dress
        ["marian/JP/last_affection_chat/01_wedding_dream.mp3"]    = "Mặc chiếc váy cưới này đứng bên Chỉ huy, cứ như một giấc mơ thành thật vậy ♥",
        ["marian/JP/last_affection_chat/02_bouquet_stay.mp3"]     = "Bó hoa này chứa trọn tình cảm của em dành cho anh. Hãy mãi ở bên em nhé, Chỉ huy ♥",
        ["marian/JP/last_affection_chat/03_shy_dress.mp3"]        = "Mặc bộ váy này em hơi ngại một chút... Chỉ huy thấy em mặc có đẹp không? ♥",
        ["marian/JP/last_affection_chat/04_take_hand_vow.mp3"]    = "Nắm tay em nhé Chỉ huy. Từ hôm nay, em thề sẽ lấp đầy mỗi ngày bằng yêu thương và ấm áp ♥",
        ["marian/JP/last_affection_chat/05_happiest_vow.mp3"]     = "Có một mái ấm để trở về bên Chỉ huy... chính là lời thề hạnh phúc nhất thế gian này ♥",
        ["marian/JP/last_affection_chat/06_heart_flutter.mp3"]    = "Nhìn Chỉ huy mỉm cười trước mặt khiến lòng em ngập tràn hạnh phúc. Em yêu anh lắm ♥",

        // EN - Marian: Last Affection Wedding Dress (Kira Buckland WAVs)
        ["marian/EN/last_affection_chat/01_like_more_than_flour.wav"] = "Em thích Chỉ huy nhiều lắm, thích hơn cả bột mì luôn ấy! ♥",
        ["marian/EN/last_affection_chat/02_love_is_bigger.wav"]       = "Chỉ huy là tuyệt nhất! Tình cảm em dành cho anh còn lớn hơn cả bộ váy này nữa ♥",
        ["marian/EN/last_affection_chat/03_all_space_in_heart.wav"]   = "Chỉ huy chiếm trọn cả trái tim em rồi đấy! ♥",
        ["marian/EN/last_affection_chat/04_hug_fall_asleep.wav"]      = "Mỗi lần ôm chặt lấy Chỉ huy là em lại ngủ ngon lành luôn~ ♥",
        ["marian/EN/last_affection_chat/05_feel_like_hug.wav"]        = "Mặc bộ đồ này khiến em có cảm giác như đang được Chỉ huy ôm vậy ♥",
        ["marian/EN/last_affection_chat/06_so_cute_commander.wav"]    = "Chỉ huy dễ thương quá đi mất~ ♥",

        // Marian Greeting / Water / Schedule
        ["marian/JP/greeting/01_welcome.mp3"]         = "Mừng Chỉ huy quay lại! Gặp lại anh em vui lắm ♥",
        ["marian/JP/greeting/02_protect.mp3"]         = "Lần này em nhất định sẽ bảo vệ Chỉ huy. Hôm nay em ở bên anh nhé ♥",
        ["marian/JP/greeting/03_home.mp3"]            = "Ở cạnh Chỉ huy lúc nào lòng em cũng thấy thật ấm áp~",
        ["marian/EN/greeting/01_protect_you.wav"]     = "Dù có chuyện gì xảy ra, em cũng sẽ bảo vệ Chỉ huy ♥",
        ["marian/EN/greeting/02_touched_heart.wav"]   = "Chỉ huy đã chạm tới trái tim em theo thật nhiều cách ♥",
        ["marian/EN/greeting/03_joyous_times.wav"]    = "Nơi này làm em nhớ tới những khoảnh khắc thật hạnh phúc cùng mọi người~",
        ["marian/JP/water/01_drink_water.mp3"]        = "Chỉ huy ơi, đến giờ uống nước rồi nhé~ 💧",
        ["marian/JP/water/02_hydration.mp3"]          = "Nghỉ tay một chút rồi bổ sung nước đi nào Chỉ huy! 💧",
        ["marian/JP/water/03_thirsty.mp3"]            = "Chỉ huy có khát không? Đừng làm quá sức, uống ngụm nước nhé 💧",
        ["marian/JP/water/04_care.mp3"]               = "Vì em muốn Chỉ huy luôn khỏe mạnh nên hãy uống một cốc nước nha~ 💧",
        ["marian/EN/water/01_sodas_drink.wav"]        = "Chỉ huy ơi, tủ lạnh đầy đồ uống rồi — uống ngụm nước cùng em nào! 💧",
        ["marian/EN/water/02_open_up.wav"]            = "Nào Chỉ huy, há miệng ra uống một ngụm nước nào~ 💧",
        ["marian/EN/water/03_waiting_fine.wav"]       = "Em chờ Chỉ huy uống xong một ngụm nước rồi làm tiếp nhé~ 💧",
        ["marian/EN/water/04_keep_waiting.wav"]       = "Em vẫn ở đây đợi Chỉ huy nghỉ mắt và uống nước nha 💧",
        ["marian/JP/schedule/01_schedule_time.mp3"]   = "Chỉ huy ơi, đến giờ lịch trình rồi nhé!",
        ["marian/JP/schedule/02_reminder.mp3"]        = "Em nhắc Chỉ huy đừng quên lịch hẹn lúc này nha~",
        ["marian/JP/schedule/03_ready.mp3"]           = "Em sẵn sàng đồng hành cùng Chỉ huy rồi đây!",
        ["marian/EN/schedule/01_commander.wav"]       = "Chỉ huy ơi! Đến giờ rồi đấy!",
        ["marian/EN/schedule/02_yes_what_is_it.wav"]  = "Vâng, Chỉ huy cần gì ạ?",
        ["marian/EN/schedule/03_im_ready.wav"]        = "Em sẵn sàng rồi Chỉ huy!",
        ["marian/EN/schedule/04_always_ready.wav"]    = "Em luôn sẵn sàng bên cạnh Chỉ huy!",

        // ==================== GUILTY: MIGHTY BUNNY ====================
        // EN - Guilty (Brittany Lauda WAVs)
        ["guilty/EN/chat/01_outfit_nice.wav"]             = "Bộ đồ này cũng không quá... gò bó. Thật ra mặc khá thích đấy~",
        ["guilty/EN/chat/02_stay_still_counselor.wav"]    = "Em sẽ đứng yên... Cố vấn muốn làm gì cũng được hết nhé~ ♥",
        ["guilty/EN/chat/03_made_me_wear_this.wav"]       = "Chính anh bắt em mặc bộ này mà lại nỡ lơ em sao? Lại đây nắm tay em nào ♥",
        ["guilty/EN/chat/04_loosen_restraints.wav"]       = "Cố vấn ơi, em thấy hơi chật... Anh nới lỏng giúp em được không? Hay tháo hẳn ra luôn cũng được...",
        ["guilty/EN/chat/05_handle_me.wav"]               = "Anh thật sự nghĩ... mình có thể kiềm chế được em sao~?",
        ["guilty/EN/chat/06_hug_you_tight.wav"]           = "Em ôm chặt lấy anh một cái được không? ♥",
        ["guilty/EN/greeting/01_summer_look.wav"]         = "Bộ đồ mới của em... Cố vấn thấy sao nào? ♥",
        ["guilty/EN/greeting/02_want_to_hold_hand.wav"]   = "Lại gần chút nữa đi... Em muốn nắm lấy tay anh, Cố vấn à ♥",
        ["guilty/EN/greeting/03_being_with_you.wav"]      = "Cải tạo cũng có điểm tuyệt vời đấy... như việc được ở cạnh Cố vấn thế này ♥",
        ["guilty/EN/reminder/01_ice_cream_drink.wav"]     = "Cố vấn có muốn nghỉ tay uống chút gì mát cùng em không? 💧",
        ["guilty/EN/reminder/02_whats_the_matter.wav"]    = "Có chuyện gì thế, Cố vấn...?",
        ["guilty/EN/reminder/03_my_turn_counselor.wav"]   = "Đến lượt em rồi đấy, Cố vấn~",
        ["guilty/EN/reminder/04_need_me_counselor.wav"]   = "Cố vấn cần em sao...?",

        // JP - Guilty
        ["guilty/JP/chat/01_bunny_position.mp3"]          = "Cố vấn thích kiểu tư thế này lắm đúng không... hihi ♥",
        ["guilty/JP/chat/02_handle_outfit.mp3"]           = "Anh nghĩ mình đủ sức kiềm chế em ngay cả khi mặc bộ đồ này sao...?",
        ["guilty/JP/chat/03_too_handsy.mp3"]              = "Đừng tưởng em đang bị trói mà anh muốn chạm vào đâu cũng được nhé...?",
        ["guilty/JP/chat/04_bunny_luck.mp3"]              = "Nghe nói thỏ con mang lại may mắn đấy... Em sẽ chia sẻ may mắn cho Cố vấn nhé ♥",
        ["guilty/JP/chat/05_hold_hand_wait.mp3"]          = "Nếu em ngoan ngoãn đứng yên thì anh sẽ nắm tay em đúng không...? Vậy em sẽ ngoan chờ anh~",
        ["guilty/JP/chat/06_do_anything.mp3"]             = "Vì Cố vấn, em sẵn sàng làm bất cứ điều gì... cứ gọi em bất cứ lúc nào nhé ♥",
        ["guilty/JP/greeting/01_welcome_counselor.mp3"]   = "Mừng về nhé, Cố vấn... Bộ đồ này có hợp với em không? Lại gần đây nhìn kỹ hơn đi nào ♥",
        ["guilty/JP/greeting/02_hold_hand_greeting.mp3"]  = "Này Cố vấn... lại gần hơn chút nữa đi. Em muốn nắm chặt lấy tay anh ♥",
        ["guilty/JP/greeting/03_stay_with_me.mp3"]        = "Cải tạo xong cũng có điều tuyệt vời đấy... như việc được ở ngay bên cạnh Cố vấn thế này ♥",
        ["guilty/JP/reminder/01_water_break_counselor.mp3"] = "Cố vấn thấy khát chưa? Uống chút nước mát với em đi nào... đây này 💧",
        ["guilty/JP/reminder/02_schedule_counselor.mp3"]  = "Này Cố vấn... đến giờ hẹn rồi đấy. Nếu anh quên là em không thả anh ra đâu nhé?",
        ["guilty/JP/reminder/03_my_turn.mp3"]             = "Đến lượt em rồi đúng không, Cố vấn... Anh cần em giúp gì nào?",
        ["guilty/JP/reminder/04_need_me.mp3"]             = "Cố vấn gọi em sao? Em luôn ở ngay đây, nhớ nghỉ ngơi đầy đủ đấy nhé ♥",

        // ==================== ADE: AGENT BUNNY (FULL 23 EN + 23 JP CLIPS!) ====================
        // EN - Ade: Agent Bunny (Crystal Lee WAVs)
        ["ade/EN/chat/01_staring_at_me.wav"]              = "... A-anh có cần gì không ạ, Chủ nhân? Anh cứ nhìn chằm chằm em như thế... em hơi ngại đấy ạ.",
        ["ade/EN/chat/02_agent_training.wav"]             = "Hihi, lần này em còn được huấn luyện đặc vụ bài bản nữa đấy. Mong sớm có dịp thể hiện cho Chủ nhân xem ạ.",
        ["ade/EN/chat/03_prefer_bunny.wav"]               = "C-có lẽ nào... Chủ nhân thích cô gái thỏ hơn hầu gái sao ạ?",
        ["ade/EN/chat/04_showing_this_side.wav"]          = "Không hẳn là em xấu hổ đâu ạ... chỉ là cho Chủ nhân thấy dáng vẻ này của em hơi bối rối một chút...",
        ["ade/EN/chat/05_such_a_tease.wav"]               = "Chủ nhân cứ thích trêu em mãi thôi... nhưng dù vậy, em thật sự rất vui đấy ạ ♥",
        ["ade/EN/chat/06_really_like_you.wav"]            = "Kể cả khi em ăn mặc thế này mà Chủ nhân vẫn khen đẹp... Hihi, em thật sự rất thích Chủ nhân ạ ♥",
        ["ade/EN/chat/07_stop_staring.wav"]               = "X-xin đừng nhìn chằm chằm em như vậy nữa mà...! Ahhh...!",
        ["ade/EN/chat/08_so_embarrassing.wav"]            = "Ngại quá đi mất, ngại quá đi mất, thật sự ngại quá đi mất...",
        ["ade/EN/chat/09_dont_hate_dressed.wav"]          = "Chủ nhân... không ghét trang phục này của em chứ ạ...?",
        ["ade/EN/chat/10_what_doing_here.wav"]            = "Ch-Chủ nhân?! Sao ngài lại ở đây thế ạ?!",
        ["ade/EN/chat/11_too_embarrassing_run_into.wav"]  = "Chắc em không đụng mặt Chủ nhân đâu nhỉ...? Bị ngài thấy bộ dạng này thì xấu hổ lắm...",
        ["ade/EN/chat/12_bunny_event_cafe.wav"]           = "Hihi. Tổ chức một sự kiện cô gái thỏ ở Maid Cafe chắc sẽ vui lắm đấy ạ.",
        ["ade/EN/chat/13_eye_contact.wav"]                = "Suýt chút nữa thì em chạm ánh mắt với Chủ nhân rồi...!",
        ["ade/EN/chat/14_getting_embarrassed.wav"]        = "Ôi trời ơi... em lại thấy ngại nữa rồi...",
        ["ade/EN/chat/15_master_stop.wav"]                = "Ch-Chủ nhân... Dừng lại đi ạ...",
        ["ade/EN/chat/16_accept_later.wav"]               = "E-em thật sự xin lỗi, nhưng liệu em có thể nhận sau được không ạ...?",
        ["ade/EN/greeting/01_welcome_bunny.wav"]          = "Mừng Chủ nhân trở về. Hôm nay em sẽ phục vụ ngài trong vai trò một cô gái thỏ ạ ♥",
        ["ade/EN/greeting/02_are_you_well.wav"]           = "Chủ nhân có khỏe không ạ? Hihi, tuy trang phục khác thường ngày nhưng em vẫn sẽ phục vụ ngài thật chu đáo ạ.",
        ["ade/EN/greeting/03_get_it_done_perfectly.wav"]  = "Phù... Em ổn rồi ạ. Em sẽ hoàn thành mọi việc một cách hoàn hảo.",
        ["ade/EN/reminder/01_yes_master_listening.wav"]   = "Vâng, Chủ nhân. Em đang lắng nghe ạ.",
        ["ade/EN/reminder/02_im_ready_master.wav"]        = "Em đã sẵn sàng rồi ạ, Chủ nhân.",
        ["ade/EN/reminder/03_mission_complete.wav"]       = "Hoàn thành nhiệm vụ rồi ạ, Chủ nhân.",
        ["ade/EN/reminder/04_as_long_as_you_like.wav"]    = "Chỉ cần Chủ nhân thích thì em mặc trang phục nào cũng không thành vấn đề ạ ♥",

        // JP - Ade: Agent Bunny
        ["ade/JP/chat/01_staring_at_me.mp3"]              = "... A-anh có cần gì không ạ, Chủ nhân? Anh cứ nhìn chằm chằm em như thế... em hơi ngại đấy ạ.",
        ["ade/JP/chat/02_agent_training.mp3"]             = "Hihi, lần này em còn được huấn luyện đặc vụ bài bản nữa đấy. Mong sớm có dịp thể hiện cho Chủ nhân xem ạ.",
        ["ade/JP/chat/03_prefer_bunny.mp3"]               = "C-có lẽ nào Chủ nhân... thích cô gái thỏ hơn hầu gái sao ạ...?",
        ["ade/JP/chat/04_showing_this_side.mp3"]          = "Không hẳn là em xấu hổ đâu ạ... chỉ là cho Chủ nhân thấy dáng vẻ này của em khiến em hơi bối rối một chút...",
        ["ade/JP/chat/05_such_a_tease.mp3"]               = "Chủ nhân cứ thích trêu em mãi thôi... nhưng dù vậy, em thật sự rất vui đấy ạ ♥",
        ["ade/JP/chat/06_really_like_you.mp3"]            = "Kể cả khi em ăn mặc thế này mà Chủ nhân vẫn khen đẹp... Hihi, em thật sự rất thích Chủ nhân ạ ♥",
        ["ade/JP/chat/07_stop_staring.mp3"]               = "X-xin đừng nhìn chằm chằm em như vậy nữa mà...! Ahhh...!",
        ["ade/JP/chat/08_so_embarrassing.mp3"]            = "Ngại quá đi mất, ngại quá đi mất, thật sự ngại quá đi mất...",
        ["ade/JP/chat/09_dont_hate_dressed.mp3"]          = "Chủ nhân... không ghét trang phục này của em chứ ạ...?",
        ["ade/JP/chat/10_what_doing_here.mp3"]            = "Ch-Chủ nhân?! Sao ngài lại ở đây thế ạ?!",
        ["ade/JP/chat/11_too_embarrassing_run_into.mp3"]  = "Chắc em không đụng mặt Chủ nhân đâu nhỉ...? Bị ngài thấy bộ dạng này thì xấu hổ lắm...",
        ["ade/JP/chat/12_bunny_event_cafe.mp3"]           = "Hihi. Tổ chức một sự kiện cô gái thỏ ở Maid Cafe chắc sẽ vui lắm đấy ạ.",
        ["ade/JP/chat/13_eye_contact.mp3"]                = "Suýt chút nữa thì em chạm ánh mắt với Chủ nhân rồi...!",
        ["ade/JP/chat/14_getting_embarrassed.mp3"]        = "Ôi trời ơi... em lại thấy ngại nữa rồi...",
        ["ade/JP/chat/15_master_stop.mp3"]                = "Ch-Chủ nhân... Dừng lại đi ạ...",
        ["ade/JP/chat/16_accept_later.mp3"]               = "E-em thật sự xin lỗi, nhưng liệu em có thể nhận sau được không ạ...?",
        ["ade/JP/greeting/01_welcome_bunny.mp3"]          = "Mừng Chủ nhân trở về. Hôm nay em sẽ phục vụ ngài trong vai trò một cô gái thỏ ạ ♥",
        ["ade/JP/greeting/02_are_you_well.mp3"]           = "Chủ nhân có khỏe không ạ? Hihi, tuy trang phục khác thường ngày nhưng em vẫn sẽ phục vụ ngài thật chu đáo ạ.",
        ["ade/JP/greeting/03_get_it_done_perfectly.mp3"]  = "Phù... Em ổn rồi ạ. Dù là hầu gái hay đặc vụ, em sẽ hoàn thành mọi nhiệm vụ một cách hoàn hảo.",
        ["ade/JP/reminder/01_tea_water_break.mp3"]        = "Chủ nhân ơi, em mang nước tới rồi ạ. Ngài nghỉ tay một lát rồi uống chút nước nhé 💧",
        ["ade/JP/reminder/02_schedule_ready.mp3"]         = "Chủ nhân ơi, đến giờ rồi ạ. Em đã chuẩn bị sẵn sàng lịch trình rồi, mời ngài kiểm tra nhé.",
        ["ade/JP/reminder/03_yes_master_listening.mp3"]   = "Vâng, Chủ nhân. Em luôn lắng nghe và sẵn sàng phục vụ ngài ngay lập tức ạ.",
        ["ade/JP/reminder/04_mission_complete.mp3"]       = "Hoàn thành nhiệm vụ rồi ạ, Chủ nhân. Ngài nhớ giữ gìn sức khỏe, đừng làm việc quá sức nhé ♥"
    };

    // Exact 1-to-1 Voice -> Spine 4.1 Expression Animation mapping (keyed by "{characterId}/{category}/{fileStem}")
    private static readonly Dictionary<string, string> SyncedExpressions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Ade: Agent Bunny (c315_00.skel) — every single voice line drives its exact matching expression!
        ["ade/chat/01_staring_at_me"]              = "action",     // full flustered arms-up blush pose
        ["ade/chat/02_agent_training"]             = "delight",    // happy proud smile
        ["ade/chat/03_prefer_bunny"]               = "shy",        // shy blushing gaze
        ["ade/chat/04_showing_this_side"]          = "shy",        // shy blushing gaze
        ["ade/chat/05_such_a_tease"]               = "special",    // affectionate warm blush
        ["ade/chat/06_really_like_you"]            = "delight",    // radiant happy smile
        ["ade/chat/07_stop_staring"]               = "action",     // signature "P-please stop staring at me...! Ahhh..." arms-up blush!
        ["ade/chat/08_so_embarrassing"]            = "shy2",       // deep red embarrassed blush
        ["ade/chat/09_dont_hate_dressed"]          = "worry",      // anxious worried expression with sweat drop
        ["ade/chat/10_what_doing_here"]            = "surprise",   // startled surprised expression
        ["ade/chat/11_too_embarrassing_run_into"]  = "worry",      // nervous worried look
        ["ade/chat/12_bunny_event_cafe"]           = "delight",    // cheerful smiling eyes
        ["ade/chat/13_eye_contact"]                = "surprise2",  // panicked flustered surprise with sweat + blush
        ["ade/chat/14_getting_embarrassed"]        = "shy2",       // super red embarrassed face
        ["ade/chat/15_master_stop"]                = "surprise2",  // flustered panic surprise
        ["ade/chat/16_accept_later"]               = "no",         // shy flustered refusal
        ["ade/greeting/01_welcome_bunny"]          = "delight",
        ["ade/greeting/02_are_you_well"]           = "delight",
        ["ade/greeting/03_get_it_done_perfectly"]  = "special",
        ["ade/reminder/01_yes_master_listening"]   = "special",
        ["ade/reminder/02_im_ready_master"]        = "special",
        ["ade/reminder/03_mission_complete"]       = "delight",
        ["ade/reminder/04_as_long_as_you_like"]    = "special",
        ["ade/reminder/01_tea_water_break"]        = "delight",
        ["ade/reminder/02_schedule_ready"]         = "special",
        ["ade/reminder/03_yes_master_listening"]   = "special",
        ["ade/reminder/04_mission_complete"]       = "delight"
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, Queue<string>> _shuffleBags = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lastPlayedByKey = new(StringComparer.OrdinalIgnoreCase);

    private IWavePlayer? _outputDevice;
    private WaveStream? _activeReader;
    private WaveChannel32? _activeChannel;

    public string VoicesRootPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Voices");

    /// <summary>
    /// Returns ordered category folder candidates strictly inside this character's own voice directory.
    /// NEVER resolves into another character's folder!
    /// </summary>
    private static string[] GetCategoryCandidates(string? skinId, VoiceIntent intent)
    {
        var charId = MarianSkins.GetCharacterId(skinId);
        if (charId == "marian")
        {
            bool isQueen = string.Equals(skinId, "queen_cover", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(skinId, "queen_fb", StringComparison.OrdinalIgnoreCase);
            return intent switch
            {
                VoiceIntent.Chat => isQueen
                    ? new[] { "queen_chat", "last_affection_chat" }
                    : new[] { "last_affection_chat", "queen_chat" },
                VoiceIntent.Greeting => new[] { "greeting", isQueen ? "queen_chat" : "last_affection_chat" },
                VoiceIntent.Water    => new[] { "water", "greeting" },
                VoiceIntent.Schedule => new[] { "schedule", "greeting" },
                _                    => new[] { "last_affection_chat" }
            };
        }

        // Guilty & Ade: strictly inside their own "{charId}/{JP|EN}/" tree!
        return intent switch
        {
            VoiceIntent.Chat     => new[] { "chat" },
            VoiceIntent.Greeting => new[] { "greeting", "chat" },
            VoiceIntent.Water    => new[] { "water", "reminder", "chat" },
            VoiceIntent.Schedule => new[] { "schedule", "reminder", "chat" },
            _                    => new[] { "chat" }
        };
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

    public string? PlayForSkin(string? skinId, VoiceIntent intent, AppConfig config)
    {
        return PlayForSkinDetailed(skinId, intent, config).Caption;
    }

    /// <summary>
    /// Plays the next voice clip from this character's shuffle-bag (guaranteeing all clips play evenly
    /// with zero immediate repeats and zero cross-character leakage) and returns both its synced caption
    /// and its 1-to-1 matched Spine expression animation name (if defined).
    /// </summary>
    public VoicePlayResult PlayForSkinDetailed(string? skinId, VoiceIntent intent, AppConfig config)
    {
        var charId = MarianSkins.GetCharacterId(skinId);
        var lang = string.Equals(config.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase) ? "EN" : "JP";
        var candidates = GetCategoryCandidates(skinId, intent);

        foreach (var category in candidates)
        {
            var dir = Path.Combine(VoicesRootPath, charId, lang, category);
            if (!Directory.Exists(dir)) continue;

            var files = Directory.EnumerateFiles(dir)
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (files.Count == 0) continue;

            var chosen = PickFromShuffleBag($"{charId}:{lang}:{category}", files);

            if (!config.Muted && config.Volume > 0.01)
            {
                PlayFile(chosen, (float)Math.Clamp(config.Volume, 0.0, 1.0));
            }

            var fileName = Path.GetFileName(chosen);
            var stem = Path.GetFileNameWithoutExtension(chosen);
            var captionKey = $"{charId}/{lang}/{category}/{fileName}";
            var exprKey = $"{charId}/{category}/{stem}";

            SyncedCaptions.TryGetValue(captionKey, out var caption);
            SyncedExpressions.TryGetValue(exprKey, out var exprAnim);
            return new VoicePlayResult(caption, exprAnim);
        }

        return new VoicePlayResult(null, null);
    }

    private string PickFromShuffleBag(string key, List<string> files)
    {
        if (files.Count == 1) return files[0];

        lock (_sync)
        {
            if (!_shuffleBags.TryGetValue(key, out var bag) || bag.Count == 0)
            {
                var shuffled = files.OrderBy(_ => Random.Shared.Next()).ToList();
                // Prevent immediate repeat across reshuffle boundary
                if (_lastPlayedByKey.TryGetValue(key, out var last)
                    && shuffled.Count > 1
                    && string.Equals(shuffled[0], last, StringComparison.OrdinalIgnoreCase))
                {
                    (shuffled[0], shuffled[^1]) = (shuffled[^1], shuffled[0]);
                }
                bag = new Queue<string>(shuffled);
                _shuffleBags[key] = bag;
            }

            // Skip any file deleted from disk since the bag was built
            while (bag.Count > 0)
            {
                var next = bag.Dequeue();
                if (files.Contains(next, StringComparer.OrdinalIgnoreCase))
                {
                    _lastPlayedByKey[key] = next;
                    return next;
                }
            }

            var fallback = files[Random.Shared.Next(files.Count)];
            _lastPlayedByKey[key] = fallback;
            return fallback;
        }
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

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using DotNetEnv;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

Env.TraversePath().Load();

string tkn = Env.GetString("TELEGRAM_BOT_TOKEN");

var bot = new TelegramBotClient(tkn);
using var cts = new CancellationTokenSource();

var userModes = new ConcurrentDictionary<long, BotMode>();

bot.StartReceiving(
    updateHandler: HandleUpdateAsync,
    errorHandler: HandleErrorAsync,
    cancellationToken: cts.Token
);

Console.WriteLine("Start");
Console.ReadLine();
cts.Cancel();

ReplyKeyboardMarkup kb_update(BotMode mode)  {
    return new ReplyKeyboardMarkup(new[] {new KeyboardButton[]
        {
            mode == BotMode.OnlySuccess ? "*Only Success" : "Only Success",
            mode == BotMode.AllIps ? "*All IPs" : "All IPs" 
        }
    }) {ResizeKeyboard = true};
}

string json_for_OnlySuccess(JsonElement root) {
    var ips = ips_from_traffic(root);
    return json_create(ips);
}

string json_for_AllIPs(JsonElement root) {
    var ips = ips_from_traffic(root);
    ips.UnionWith(ips_from_events(root));
    return json_create(ips);
}

HashSet<string> ips_from_traffic(JsonElement root) {
    return root.GetProperty("traffic")
        .EnumerateArray()
        .Where(entry => entry.GetProperty("family").GetString() == "IPv4")
        .Select(entry => entry.GetProperty("local_address").GetString()!)
        .ToHashSet();
}

HashSet<string> ips_from_events(JsonElement root) {
    return root.GetProperty("events")
        .EnumerateArray()
        .Where(entry => entry.GetProperty("family").GetInt32() == 2)
        .Select(entry => entry.GetProperty("remote address").GetString()!)
        .ToHashSet();
}

string json_create(HashSet<string> ips) {
    var result = ips.Select(address => new {hostname = address, ip = "" });
    return JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
}

async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken ct) {
    if (update.Message is not { From: { } user } message) {
        return;
    }

    var chatId = message.Chat.Id;
    var userId = user.Id;
    var tx = message.Text;
    var mode = userModes.GetOrAdd(userId, BotMode.AllIps);
    
    var text = tx?.TrimStart('*');

    if (text == "Only Success") {
        mode = BotMode.OnlySuccess;
        userModes[userId] = mode;
        await botClient.SendMessage(chatId, "Mode selected: Only Success", replyMarkup: kb_update(mode), cancellationToken: ct);
    } else if (text == "All IPs") {
        mode = BotMode.AllIps;
        userModes[userId] = mode;
        await botClient.SendMessage(chatId, "Mode selected: All IPs", replyMarkup: kb_update(mode), cancellationToken: ct);
    } else if (text == "/mode") {
        await botClient.SendMessage(chatId, $"Current mode: {mode}", cancellationToken: ct);
    } else if (message.Document is { } document)  {
        if (document.FileName?.EndsWith(".json", StringComparison.OrdinalIgnoreCase) != true) {
            await botClient.SendMessage(chatId, "Only .json", cancellationToken: ct);
            return;
        }

        try {
            using var memoryStream = new MemoryStream();
        
            await botClient.GetInfoAndDownloadFile(document.FileId, memoryStream, ct);
            memoryStream.Position = 0;
            
            using var jsondoc = JsonDocument.Parse(memoryStream);

            string result = mode switch {
                BotMode.OnlySuccess => json_for_OnlySuccess(jsondoc.RootElement),
                BotMode.AllIps => json_for_AllIPs(jsondoc.RootElement)
            };
            
            using var outputStream = new MemoryStream(Encoding.UTF8.GetBytes(result));

            await botClient.SendDocument(chatId,
                InputFile.FromStream(outputStream, "output.json"),
                cancellationToken: ct
            );
            
        } catch (JsonException) {
            await botClient.SendMessage(chatId, "Error (json)", cancellationToken: ct);
        }
        
    } else {
        await botClient.SendMessage(
            chatId: chatId,
            text: "Select the mode via button, check the current mode via /mode, or send me file",
            replyMarkup: kb_update(mode),
            cancellationToken: ct
        );
    }
}

Task HandleErrorAsync(ITelegramBotClient botClient, Exception exception, CancellationToken ct) {
    Console.WriteLine($"Error: {exception.Message}");
    return Task.CompletedTask;
}

enum BotMode {
    OnlySuccess,
    AllIps
}
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ryadom.Core;

namespace Ryadom.IntegrationTests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var testRoot = Path.Combine(Path.GetTempPath(), "RyadomTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testRoot);
        Console.WriteLine($"Ryadom integration tests\nTemp: {testRoot}\n");

        try
        {
            await RunAsync("Конфигурация и стойкий идентификатор", () => TestConfig(testRoot));
            await RunAsync("Буфер обмена, рассылка, история и новые поля обнаружения", () => TestNewFeatures(testRoot));
            await RunAsync("Обнаружение, переименование и уход в офлайн", () => TestDiscovery(testRoot));
            await RunAsync("Полный цикл: подтверждение, прогресс, вложенные папки, конфликты имён", () => TestMainTransferFlow(testRoot));
            await RunAsync("Отказ, запоминание доверия и автоматический приём", () => TestTrustFlow(testRoot));
            await RunAsync("Отмена ожидания согласия и тайм-аут", () => TestCancelAndTimeout(testRoot));
            await RunAsync("Защита от path traversal и подмены ключа", () => TestMaliciousOffers(testRoot));
            await RunAsync("Обнаружение повреждения данных", () => TestIntegrityFailure(testRoot));
            await RunAsync("Отмена приёма получателем", () => TestReceiverCancel(testRoot));
            await RunAsync("Настройки обновлений и трея сохраняются", () => TestUpdatePreferences(testRoot));
            await RunAsync("Проверка релиза GitHub и сравнение версий", () => TestUpdateCheck(testRoot));
            await RunAsync("Загрузка обновления с проверкой SHA-256", () => TestUpdateDownload(testRoot));
            await RunAsync("Замена EXE обновления", () => TestUpdateInstaller(testRoot));
            await RunAsync("Трансляция на ТВ: протокол и HTTP-видео", () => TestCastProtocol(testRoot));
            await RunAsync("Обнаружение ТВ-приёмника и порт трансляции", () => TestTvDiscovery(testRoot));
        }
        finally
        {
            try
            {
                await Task.Delay(350);
                Directory.Delete(testRoot, true);
            }
            catch
            {
            }
        }

        Console.WriteLine($"\nИтого: {_passed} успешно, {_failed} с ошибкой.");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        Console.Write($"• {name} ... ");
        var sw = Stopwatch.StartNew();
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"OK ({sw.ElapsedMilliseconds} мс)");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL\n  {ex.GetType().Name}: {ex.Message}\n{Indent(ex.StackTrace)}");
        }
    }

    private static string Indent(string? text) =>
        string.Join('\n', (text ?? "").Split('\n').Select(l => "    " + l));

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("Проверка не пройдена: " + message);
        }
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception($"Проверка не пройдена: {message}. Ожидалось «{expected}», получено «{actual}».");
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 7000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Не дождались: " + description);
    }

    private static Task TestConfig(string root)
    {
        var dir = Path.Combine(root, "config");
        var store = new ConfigStore(dir);
        var first = store.LoadOrCreate();
        Assert(IdentityCrypto.IsValidIdentity(first.DeviceId, first.PrivateKey), "идентификатор должен быть валиден");
        Assert(!string.IsNullOrWhiteSpace(first.DisplayName), "имя по умолчанию");
        Assert(first.ReceiveFolder.EndsWith("Ryadom", StringComparison.OrdinalIgnoreCase), "папка приёма по умолчанию — с латинским именем Ryadom");
        var second = new ConfigStore(dir).LoadOrCreate();
        Equal(first.DeviceId, second.DeviceId, "идентификатор сохраняется между запусками");

        var payload = "тестовая строка";
        var signature = IdentityCrypto.Sign(first.PrivateKey, payload);
        Assert(IdentityCrypto.Verify(IdentityCrypto.GetPublicKeyBase64(first.PrivateKey), payload, signature), "подпись проверяется");
        Assert(!IdentityCrypto.Verify(IdentityCrypto.GetPublicKeyBase64(first.PrivateKey), payload + "!", signature), "изменённые данные не проходят проверку");

        var cleaned = ConfigStore.SanitizeDisplayName("  Мой\u0001   ПК  ", "fallback");
        Equal("Мой ПК", cleaned, "очистка имени");
        Equal(UpdateInstallMode.Manual, first.UpdateMode, "режим обновлений по умолчанию — ручной");
        Assert(!first.AlwaysMinimizeToTray, "сворачивание в трей по умолчанию выключено");
        Assert(first.PlayNotificationSounds, "звуковые уведомления включены по умолчанию");
        Equal(AppLanguage.English, first.Language, "язык по умолчанию для первого запуска — английский");
        Assert(!first.LanguageChosen, "первый запуск требует выбора языка");
        Equal(47820, first.UdpPort, "UDP-порт по умолчанию");
        Equal(47821, first.TcpPort, "TCP-порт по умолчанию");
        Equal(47830, first.PhoneServerPort, "порт сервера телефона по умолчанию");
        Equal(360, first.UpdateCheckIntervalMinutes, "интервал проверки обновлений по умолчанию — 360 минут");
        Assert(!first.IncludeBetaUpdates, "бета-версии по умолчанию не запрашиваются");
        Equal("", first.LastSeenVersion, "версия показа окна «Что нового» изначально не задана");
        first.LastSeenVersion = "1.5.4";
        store.Save(first);
        Equal("1.5.4", store.LoadOrCreate().LastSeenVersion, "версия показа окна «Что нового» сохраняется");
        return Task.CompletedTask;
    }

    private static async Task TestNewFeatures(string root)
    {
        await using var pair = await StartPairAsync(
            root,
            "features",
            appVersion: "1.7",
            deviceTypeA: "laptop",
            deviceTypeB: "phone");

        var seenB = pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId);
        Equal("phone", seenB.DeviceType, "тип устройства из обнаружения");
        Equal("1.7", seenB.AppVersion, "версия приложения из обнаружения");
        Equal("laptop", pair.A.DeviceType, "локальный тип устройства");

        pair.B.SetAllowDiscovery(false);
        await WaitUntilAsync(
            () => !pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId).IsOnline,
            "скрытое устройство перестаёт быть видимым");
        pair.B.SetAllowDiscovery(true);
        await WaitUntilAsync(
            () => pair.A.GetPeers().Any(p => p.Id == pair.B.DeviceId && p.IsOnline),
            "устройство снова становится видимым");

        pair.B.SetClipboardSyncEnabled(true);
        pair.B.SetLocalClipboardText("текст в буфере");
        await WaitUntilAsync(
            () => pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId).ClipboardAvailable,
            "доступность буфера приходит в discovery");
        var clipboardText = await pair.A.FetchClipboardAsync(pair.B.DeviceId);
        Equal("текст в буфере", clipboardText, "текст буфера получен с другого устройства");

        var filePath = Path.Combine(pair.Root, "broadcast.txt");
        File.WriteAllText(filePath, "рассылка");
        var source = new SendSource(filePath, "broadcast.txt", new FileInfo(filePath).Length);

        var broadcastRefused = false;
        try
        {
            pair.A.BeginBroadcast(new[] { source });
        }
        catch (InvalidOperationException)
        {
            broadcastRefused = true;
        }

        Assert(broadcastRefused, "рассылка выключена по умолчанию");
        pair.A.SetTrusted(pair.B.DeviceId, pair.B.DisplayName, true);
        pair.A.SetBroadcastEnabled(true);
        var broadcast = pair.A.BeginBroadcast(new[] { source });
        Equal(1, broadcast.TransferIds.Count, "рассылка ушла одному доверенному устройству");
        Equal(0, broadcast.SkippedNames.Count, "рассылка без пропущенных устройств");
        await WaitUntilAsync(
            () => pair.A.GetTransferSnapshots().Any(t => t.Id == broadcast.TransferIds[0] && t.Status == TransferStatus.Completed),
            "рассылка доставлена");
        await WaitUntilAsync(
            () => pair.A.TransferHistory.Any(h => h.Id == broadcast.TransferIds[0] && h.Status == TransferStatus.Completed),
            "история сохранила завершённую рассылку");

        var outgoing = pair.A.TransferHistory.First(h => h.Id == broadcast.TransferIds[0]);
        var repeatedId = pair.A.RepeatHistoryEntry(outgoing.Id);
        await WaitUntilAsync(
            () => pair.A.GetTransferSnapshots().Any(t => t.Id == repeatedId && t.Status == TransferStatus.Completed),
            "повтор истории доставлен");
        Assert(pair.A.TransferHistory.Count >= 2, "повтор добавлен в историю");

        pair.A.SetBroadcastEnabled(false);
        var selectiveRefused = false;
        try
        {
            pair.A.BeginSendToMany(new[] { pair.B.DeviceId }, new[] { source });
        }
        catch (InvalidOperationException)
        {
            selectiveRefused = true;
        }

        Assert(selectiveRefused, "выборочная рассылка уважает общий переключатель");
        pair.A.SetBroadcastEnabled(true);

        var selective = pair.A.BeginSendToMany(
            new[] { pair.B.DeviceId, pair.B.DeviceId, "missing-device" },
            new[] { source });
        Equal(1, selective.TransferIds.Count, "выборочная рассылка уходит только выбранному устройству");
        Equal(0, selective.SkippedNames.Count, "неизвестный идентификатор не считается устройством в сети");
        await WaitUntilAsync(
            () => pair.A.GetTransferSnapshots().Any(t => t.Id == selective.TransferIds[0] && t.Status == TransferStatus.Completed),
            "выборочная рассылка доставлена");

        var noTargetsRefused = false;
        try
        {
            pair.A.BeginSendToMany(new[] { "missing-device" }, new[] { source });
        }
        catch (InvalidOperationException)
        {
            noTargetsRefused = true;
        }

        Assert(noTargetsRefused, "выборочная рассылка без устройств в сети отклоняется");

        await WaitUntilAsync(
            () => pair.B.TransferHistory.Any(h => h.Id == repeatedId && h.Direction == TransferDirection.Incoming),
            "входящая передача попала в историю получателя");
        var incoming = pair.B.TransferHistory.First(h => h.Id == repeatedId);
        var incomingRepeatRefused = false;
        try
        {
            pair.B.RepeatHistoryEntry(incoming.Id);
        }
        catch (InvalidOperationException)
        {
            incomingRepeatRefused = true;
        }

        Assert(incomingRepeatRefused, "входящую передачу нельзя повторить как исходящую");

        pair.B.SetLocalClipboardText(null);
        await WaitUntilAsync(
            () => !pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId).ClipboardAvailable,
            "пустой буфер перестаёт быть доступным");
        var clipboardRefused = false;
        try
        {
            await pair.A.FetchClipboardAsync(pair.B.DeviceId);
        }
        catch (InvalidOperationException)
        {
            clipboardRefused = true;
        }

        Assert(clipboardRefused, "пустой буфер не отдаётся");

        var savedA = new ConfigStore(Path.Combine(pair.Root, "A", "profile")).LoadOrCreate();
        Assert(savedA.BroadcastEnabled, "настройка рассылки сохраняется");
        Assert(savedA.TransferHistory.Count >= 2, "история передач сохраняется на диске");
        var savedB = new ConfigStore(Path.Combine(pair.Root, "B", "profile")).LoadOrCreate();
        Assert(savedB.ClipboardSyncEnabled, "настройка буфера сохраняется");
    }

    private static Task TestUpdatePreferences(string root)
    {
        var dir = Path.Combine(root, "preferences");
        var smbFolder = Path.Combine(dir, "smb-share");
        var store = new ConfigStore(dir);
        var coordinator = new TransferCoordinator(store);
        try
        {
            coordinator.SetUpdateMode(UpdateInstallMode.Automatic);
            coordinator.SetAlwaysMinimizeToTray(true);
            coordinator.SetPlayNotificationSounds(false);
            Assert(!coordinator.TvCastEnabled, "трансляция на ТВ выключена по умолчанию");
            coordinator.SetTvCastEnabled(true);
            Assert(coordinator.CastModuleEnabled, "модуль трансляции включён по умолчанию");
            coordinator.SetCastModuleEnabled(false);
            coordinator.SetLanguage(AppLanguage.Russian);
            coordinator.SetUpdateCheckIntervalMinutes(45);
            coordinator.SetPorts(47920, 47921, 47930);
            coordinator.SetIncludeBetaUpdates(true);
            coordinator.SetSmbFolder(smbFolder);
            var json = File.ReadAllText(store.ConfigPath, Encoding.UTF8);
            Assert(json.Contains("\"updateMode\": \"automatic\"", StringComparison.Ordinal), "режим обновлений сохраняется строкой в JSON");
            Assert(json.Contains("\"alwaysMinimizeToTray\": true", StringComparison.Ordinal), "настройка трея сохраняется в JSON");
            Assert(json.Contains("\"playNotificationSounds\": false", StringComparison.Ordinal), "настройка звуков сохраняется в JSON");
            Assert(json.Contains("\"language\": \"russian\"", StringComparison.Ordinal), "выбранный язык сохраняется в JSON");
            Assert(json.Contains("\"languageChosen\": true", StringComparison.Ordinal), "отметка о выборе языка сохраняется в JSON");
            Assert(json.Contains("\"updateCheckIntervalMinutes\": 45", StringComparison.Ordinal), "интервал проверки обновлений сохраняется в JSON");
            Assert(json.Contains("\"phoneServerPort\": 47930", StringComparison.Ordinal), "порт сервера телефона сохраняется в JSON");
            Assert(json.Contains("\"includeBetaUpdates\": true", StringComparison.Ordinal), "настройка бета-версий сохраняется в JSON");
        }
        finally
        {
            coordinator.Dispose();
        }

        var reloaded = new TransferCoordinator(new ConfigStore(dir));
        try
        {
            Equal(UpdateInstallMode.Automatic, reloaded.UpdateMode, "режим обновлений восстанавливается после перезапуска");
            Assert(reloaded.AlwaysMinimizeToTray, "настройка трея восстанавливается после перезапуска");
            Assert(!reloaded.PlayNotificationSounds, "настройка звуков восстанавливается после перезапуска");
            Equal(AppLanguage.Russian, reloaded.Language, "язык восстанавливается после перезапуска");
            Assert(reloaded.LanguageChosen, "выбор языка сохраняется после перезапуска");
            Equal(45, reloaded.UpdateCheckIntervalMinutes, "интервал проверки обновлений восстанавливается после перезапуска");
            Equal(47920, reloaded.ConfiguredUdpPort, "UDP-порт восстанавливается после перезапуска");
            Equal(47921, reloaded.ConfiguredTcpPort, "TCP-порт восстанавливается после перезапуска");
            Equal(47930, reloaded.PhoneServerPort, "порт сервера телефона восстанавливается после перезапуска");
            Assert(reloaded.IncludeBetaUpdates, "настройка бета-версий восстанавливается после перезапуска");
            Assert(reloaded.TvCastEnabled, "настройка трансляции на ТВ восстанавливается после перезапуска");
            Assert(!reloaded.CastModuleEnabled, "выключенный модуль трансляции остаётся выключенным после перезапуска");
            Equal(Path.GetFullPath(smbFolder), reloaded.SmbFolder, "папка SMB восстанавливается после перезапуска");
            reloaded.SetUpdateMode(UpdateInstallMode.PromptToInstall);
            var promptJson = File.ReadAllText(store.ConfigPath, Encoding.UTF8);
            Assert(promptJson.Contains("\"updateMode\": \"promptToInstall\"", StringComparison.Ordinal), "режим установки по кнопке сохраняется в JSON");
            Equal(UpdateInstallMode.PromptToInstall, new ConfigStore(dir).LoadOrCreate().UpdateMode, "режим установки по кнопке восстанавливается после перезапуска");
            reloaded.SetAlwaysMinimizeToTray(false);
            Assert(!new ConfigStore(dir).LoadOrCreate().AlwaysMinimizeToTray, "настройка трея выключается и сохраняется");
            reloaded.SetPlayNotificationSounds(true);
            Assert(new ConfigStore(dir).LoadOrCreate().PlayNotificationSounds, "звуки снова включаются и сохраняются");
        }
        finally
        {
            reloaded.Dispose();
        }

        return Task.CompletedTask;
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<Uri> Requests { get; } = new();
        public List<string?> UserAgents { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            UserAgents.Add(request.Headers.UserAgent.ToString());
            return Task.FromResult(_responder(request));
        }
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string ReleaseJson(
        string tag,
        bool prerelease = false,
        string exeUrl = "https://api.test/files/Ryadom.exe",
        string? exeDigest = null,
        string sumsUrl = "https://api.test/files/SHA256SUMS.txt",
        long exeSize = 128)
    {
        var digestProperty = exeDigest is null ? "" : $",\"digest\":\"sha256:{exeDigest}\"";
        return $$"""
            {
              "tag_name": "{{tag}}",
              "name": "Рядом {{tag.TrimStart('v')}}",
              "html_url": "https://github.com/yaxera/Ryadom-App/releases/tag/{{tag}}",
              "body": "Описание релиза",
              "draft": false,
              "prerelease": {{prerelease.ToString().ToLowerInvariant()}},
              "assets": [
                {"name":"Ryadom.exe","browser_download_url":"{{exeUrl}}","size":{{exeSize}}{{digestProperty}}},
                {"name":"SHA256SUMS.txt","browser_download_url":"{{sumsUrl}}","size":90}
              ]
            }
            """;
    }

    private static async Task TestUpdateCheck(string root)
    {
        Equal("2.1.0", UpdateService.ParseVersion("v2.1.0")?.ToString(3), "разбор тега v2.1.0");
        Equal("1.2.3", UpdateService.ParseVersion("1.2.3-beta.1")?.ToString(3), "разбор тега с суффиксом");
        Assert(UpdateService.ParseVersion("not-a-version") is null, "некорректный тег не разбирается");
        Assert(UpdateService.CompareVersions(new Version(2, 0, 0), new Version(1, 9, 9)) > 0, "сравнение версий");
        Equal("1.5.8.1", UpdateService.ParseVersion("v1.5.8.1")?.ToString(4), "разбор четырёхчастного тега v1.5.8.1");
        Assert(UpdateService.CompareVersions(new Version(1, 5, 8, 1), new Version(1, 5, 8)) > 0,
            "четырёхчастная версия новее трёхчастной");
        Equal("1.5.8.1", new UpdateRelease(new Version(1, 5, 8, 1), "v1.5.8.1", "", "", "", Array.Empty<UpdateAssetInfo>()).DisplayVersion,
            "четырёхчастная версия отображается полностью");
        Equal("1.6", new UpdateRelease(new Version(1, 6, 0), "v1.6", "", "", "", Array.Empty<UpdateAssetInfo>()).DisplayVersion,
            "главная версия 1.6 отображается без нулевого патча");

        var release = ReleaseJson("v2.1.0");
        var handler = new StubHttpMessageHandler(_ => JsonResponse(release));
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 1, 0), new Uri("https://api.test/"));
        var found = await service.CheckLatestAsync();
        Assert(found is not null, "новый релиз должен быть найден");
        Equal("2.1", found!.DisplayVersion, "версия стабильного релиза отображается без нулевого патча");
        Equal("https://github.com/yaxera/Ryadom-App/releases/tag/v2.1.0", found.HtmlUrl, "ссылка на релиз");
        Equal(1, found.Assets.Count(a => a.Name == "Ryadom.exe"), "ассет Ryadom.exe в релизе");
        Assert(handler.Requests[0].AbsoluteUri == "https://api.test/repos/yaxera/Ryadom-App/releases/latest", "запрос к releases/latest");
        Assert(handler.UserAgents[0]!.StartsWith("Ryadom-App/1.1", StringComparison.Ordinal), "User-Agent содержит версию приложения");

        var betaListJson = "[" + ReleaseJson("v2.1.0") + "," +
                           ReleaseJson("v2.2.0-beta.1", prerelease: true) + "]";
        var betaHandler = new StubHttpMessageHandler(_ => JsonResponse(betaListJson));
        using var betaHttp = new HttpClient(betaHandler);
        var betaService = new UpdateService(betaHttp, new Version(1, 1, 0), new Uri("https://api.test/"));
        var betaFound = await betaService.CheckLatestIncludingPrereleasesAsync();
        Assert(betaFound is not null, "бета-релиз должен находиться при включённом бета-канале");
        Equal("2.2", betaFound!.DisplayVersion, "версия бета-релиза");
        Assert(betaHandler.Requests[0].AbsoluteUri ==
               "https://api.test/repos/yaxera/Ryadom-App/releases?per_page=100",
            "бета-канал запрашивает список релизов, включая pre-release");

        var currentHandler = new StubHttpMessageHandler(_ => JsonResponse(release));
        using var currentHttp = new HttpClient(currentHandler);
        var currentService = new UpdateService(currentHttp, new Version(2, 1, 0), new Uri("https://api.test/"));
        Assert(await currentService.CheckLatestAsync() is null, "та же версия не считается обновлением");
        var newerService = new UpdateService(currentHttp, new Version(2, 2, 0), new Uri("https://api.test/"));
        Assert(await newerService.CheckLatestAsync() is null, "более старая версия в релизе не откатывает приложение");

        var preHandler = new StubHttpMessageHandler(_ => JsonResponse(ReleaseJson("v3.0.0", prerelease: true)));
        using var preHttp = new HttpClient(preHandler);
        Assert(await new UpdateService(preHttp, new Version(1, 1, 0), new Uri("https://api.test/")).CheckLatestAsync() is null, "pre-release не предлагается как обновление");

        var notFoundHandler = new StubHttpMessageHandler(_ => JsonResponse("{\"message\":\"Not Found\"}", HttpStatusCode.NotFound));
        using var notFoundHttp = new HttpClient(notFoundHandler);
        try
        {
            await new UpdateService(notFoundHttp, new Version(1, 1, 0), new Uri("https://api.test/")).CheckLatestAsync();
            throw new Exception("ожидалась ошибка 404");
        }
        catch (UpdateCheckException ex)
        {
            Assert(ex.Message.Contains("не найдены", StringComparison.OrdinalIgnoreCase), "ошибка 404 объясняет причину");
        }
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public InlineProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }

    private static async Task TestUpdateDownload(string root)
    {
        var payload = new byte[350_000];
        new Random(77).NextBytes(payload);
        var hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var sums = $"{hash}  Ryadom.exe\n{new string('0', 64)}  Ryadom-1.0-win-x64.zip\n";

        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Ryadom.exe", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }

            if (path.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sums, Encoding.UTF8) };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(handler);
        var service = new UpdateService(http, new Version(1, 1, 0), new Uri("https://api.test/"));
        var release = new UpdateRelease(
            new Version(2, 1, 0),
            "v2.1.0",
            "Рядом 2.1.0",
            "https://github.com/yaxera/Ryadom-App/releases/tag/v2.1.0",
            "",
            new[]
            {
                new UpdateAssetInfo("Ryadom.exe", "https://api.test/files/Ryadom.exe", payload.Length, null),
                new UpdateAssetInfo("SHA256SUMS.txt", "https://api.test/files/SHA256SUMS.txt", sums.Length, null)
            });

        var destination = Path.Combine(root, "update-download");
        var progress = new List<UpdateDownloadProgress>();
        var path = await service.DownloadVerifiedExecutableAsync(release, destination, new InlineProgress<UpdateDownloadProgress>(progress.Add));
        Assert(File.Exists(path), "проверенный EXE сохранён");
        Assert(path.EndsWith("Ryadom-2.1.exe", StringComparison.OrdinalIgnoreCase), "имя файла содержит версию");
        Assert(File.ReadAllBytes(path).SequenceEqual(payload), "содержимое загруженного EXE совпадает");
        Assert(!File.Exists(path + ".download"), "временный .download удалён после успеха");
        Assert(progress.Count >= 2 && progress[0].BytesReceived == 0 && progress[^1].Percent == 100, "прогресс загрузки передан");
        Assert(handler.Requests.Any(u => u.AbsoluteUri.EndsWith("SHA256SUMS.txt")), "контрольная сумма взята из SHA256SUMS.txt");

        // Совпадение размера с asset.Size и SHA-256 из digest (без файла сумм).
        var digestRelease = release with
        {
            Assets = new[]
            {
                new UpdateAssetInfo("Ryadom.exe", "https://api.test/files/Ryadom.exe", payload.Length, "sha256:" + hash)
            }
        };
        var digestDir = Path.Combine(root, "update-digest");
        var digestPath = await service.DownloadVerifiedExecutableAsync(digestRelease, digestDir);
        Assert(File.ReadAllBytes(digestPath).SequenceEqual(payload), "загрузка с digest из GitHub API работает");

        // Подменённая контрольная сумма — файл не должен появиться.
        var badHash = new string('a', 64);
        var badSums = $"{badHash}  Ryadom.exe\n";
        var badHandler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/Ryadom.exe", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(badSums, Encoding.UTF8) };
        });
        using var badHttp = new HttpClient(badHandler);
        var badService = new UpdateService(badHttp, new Version(1, 1, 0), new Uri("https://api.test/"));
        var badDir = Path.Combine(root, "update-bad");
        try
        {
            await badService.DownloadVerifiedExecutableAsync(release, badDir);
            throw new Exception("ожидалась ошибка SHA-256");
        }
        catch (InvalidDataException ex)
        {
            Assert(ex.Message.Contains("сумма", StringComparison.OrdinalIgnoreCase), "ошибка объясняет несовпадение SHA-256");
        }

        Assert(!File.Exists(Path.Combine(badDir, "Ryadom-2.1.exe")), "EXE с неверной SHA-256 не сохранён");
        Assert(!File.Exists(Path.Combine(badDir, "Ryadom-2.1.exe.download")), "временный файл удалён после ошибки SHA-256");
    }

    private static Task TestUpdateInstaller(string root)
    {
        var appDir = Path.Combine(root, "installer", "app");
        var updatesDir = Path.Combine(root, "installer", "updates");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(updatesDir);
        var target = Path.Combine(appDir, "Ryadom.exe");
        var downloaded = Path.Combine(updatesDir, "Ryadom-2.1.exe");
        File.WriteAllText(target, "old version");
        File.WriteAllText(downloaded, "new version with real payload");
        Assert(UpdateInstaller.CanWriteToDirectory(appDir), "папка приложения доступна для записи");

        UpdateInstaller.ReplaceExecutable(downloaded, target);
        Equal("new version with real payload", File.ReadAllText(target), "исполняемый файл заменён новой версией");
        Assert(File.Exists(downloaded), "скачанный файл остаётся до запуска новой версии");
        Assert(!Directory.EnumerateFiles(appDir).Any(f => f.EndsWith(".new", StringComparison.Ordinal)), "временных файлов замены не осталось");
        Assert(!UpdateInstaller.CanWriteToDirectory(target), "файл не может быть каталогом для записи");
        return Task.CompletedTask;
    }

    private sealed class TestPair : IAsyncDisposable
    {
        public required TransferCoordinator A { get; init; }
        public required TransferCoordinator B { get; init; }
        public required string Root { get; init; }
        public required string InboxA { get; init; }
        public required string InboxB { get; init; }
        public required List<OfferRequest> OffersA { get; init; }
        public required List<OfferRequest> OffersB { get; init; }
        public Func<OfferRequest, (bool Accept, bool Remember)> HandlerB { get; set; } = _ => (true, false);

        public async ValueTask DisposeAsync()
        {
            A.Dispose();
            B.Dispose();
            await Task.Delay(250);
        }
    }

    private static int GetFreeUdpPort()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }

    private static async Task TestCastProtocol(string root)
    {
        var dir = Path.Combine(root, "cast");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "clip.bin");
        var data = new byte[300_000];
        new Random(12345).NextBytes(data);
        await File.WriteAllBytesAsync(file, data);

        var source = new CastVideoSource("clip.mp4", "video/mp4", data.Length, offset =>
        {
            var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous);
            stream.Position = offset;
            return Task.FromResult<Stream>(stream);
        });
        await using var server = await LocalVideoServer.StartAsync(source);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        using var fullResponse = await http.GetAsync(server.Url);
        fullResponse.EnsureSuccessStatusCode();
        var fullBytes = await fullResponse.Content.ReadAsByteArrayAsync();
        Assert(fullBytes.AsSpan().SequenceEqual(data), "видео отдаётся целиком по HTTP");
        Equal("video/mp4", fullResponse.Content.Headers.ContentType?.MediaType ?? "", "тип видео в HTTP-ответе");
        Assert(fullResponse.Headers.AcceptRanges.Contains("bytes"), "сервер сообщает Accept-Ranges");

        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, server.Url);
        rangeRequest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(100, 199);
        using var rangeResponse = await http.SendAsync(rangeRequest);
        Equal(HttpStatusCode.PartialContent, rangeResponse.StatusCode, "Range возвращает 206");
        var rangeBytes = await rangeResponse.Content.ReadAsByteArrayAsync();
        Assert(rangeBytes.AsSpan().SequenceEqual(data.AsSpan(100, 100)), "Range возвращает нужный фрагмент");
        Equal($"bytes 100-199/{data.Length}", rangeResponse.Content.Headers.ContentRange?.ToString() ?? "",
            "Content-Range корректен");

        using var badRange = new HttpRequestMessage(HttpMethod.Get, server.Url);
        badRange.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(data.Length + 10, data.Length + 20);
        using var badResponse = await http.SendAsync(badRange);
        Equal(HttpStatusCode.RequestedRangeNotSatisfiable, badResponse.StatusCode,
            "некорректный Range возвращает 416");

        // Fake TV for the video handshake and a remote stop.
        var videoListener = new TcpListener(IPAddress.Loopback, 0);
        videoListener.Start();
        var videoPort = ((IPEndPoint)videoListener.LocalEndpoint).Port;
        var videoReceiver = Task.Run(async () =>
        {
            using var tcp = await videoListener.AcceptTcpClientAsync();
            using var stream = tcp.GetStream();
            using var helloDocument = await CastProtocol.ReadJsonAsync(stream, default);
            var hello = helloDocument.RootElement;
            Equal(CastProtocol.HelloType, CastProtocol.MessageType(hello) ?? "", "получен cast-hello");
            Equal(CastProtocol.ModeVideo, CastProtocol.GetString(hello, "mode") ?? "", "режим видео");
            Equal("Клип", CastProtocol.GetString(hello, "title") ?? "", "заголовок видео");
            Equal(server.Url, CastProtocol.GetString(hello, "videoUrl") ?? "", "ссылка на видео");
            await CastProtocol.WriteJsonAsync(stream,
                new CastControlFrame { Type = CastProtocol.AcceptType }, default);
            await CastProtocol.WriteJsonAsync(stream,
                new CastControlFrame { Type = CastProtocol.StopType }, default);
        });
        using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            using var videoClient = await CastSenderClient.ConnectAsync(
                "127.0.0.1",
                videoPort,
                new CastHelloFrame
                {
                    SenderId = "sender",
                    SenderName = "Тест",
                    Mode = CastProtocol.ModeVideo,
                    Title = "Клип",
                    VideoUrl = server.Url
                },
                connectCts.Token);
            var control = await videoClient.ReadControlAsync(connectCts.Token);
            Equal(CastProtocol.StopType, control?.Type ?? "", "получен cast-stop");
        }

        await videoReceiver;
        videoListener.Stop();

        // Fake TV for a screen frame.
        var screenListener = new TcpListener(IPAddress.Loopback, 0);
        screenListener.Start();
        var screenPort = ((IPEndPoint)screenListener.LocalEndpoint).Port;
        var frame = new byte[4096];
        for (var i = 0; i < frame.Length; i++)
        {
            frame[i] = (byte)(i % 251);
        }

        var screenReceiver = Task.Run(async () =>
        {
            using var tcp = await screenListener.AcceptTcpClientAsync();
            using var stream = tcp.GetStream();
            using var helloDocument = await CastProtocol.ReadJsonAsync(stream, default);
            await CastProtocol.WriteJsonAsync(stream,
                new CastControlFrame { Type = CastProtocol.AcceptType }, default);
            var received = await CastProtocol.ReadFrameAsync(stream, CastProtocol.MaxFrameBytes, default);
            Assert(received is not null && received.AsSpan().SequenceEqual(frame),
                "кадр экрана передан без потерь");
        });
        using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            using var screenClient = await CastSenderClient.ConnectAsync(
                "127.0.0.1",
                screenPort,
                new CastHelloFrame
                {
                    SenderId = "sender",
                    SenderName = "Тест",
                    Mode = CastProtocol.ModeScreen
                },
                connectCts.Token);
            Assert(!screenClient.SupportsTypedFrames && !screenClient.SupportsScreenAudio,
                "старый приёмник получает прежние JPEG-кадры без звука");
            await screenClient.SendScreenFrameAsync(frame, connectCts.Token);
        }

        await screenReceiver;
        screenListener.Stop();

        // New TV negotiates typed frames: concurrent JPEG and PCM writes must stay separated.
        var typedListener = new TcpListener(IPAddress.Loopback, 0);
        typedListener.Start();
        var typedPort = ((IPEndPoint)typedListener.LocalEndpoint).Port;
        var frame2 = new byte[1800];
        new Random(23456).NextBytes(frame2);
        var audioPcm = new byte[960];
        new Random(34567).NextBytes(audioPcm);
        using var typedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var typedReceiver = Task.Run(async () =>
        {
            using var tcp = await typedListener.AcceptTcpClientAsync(typedTimeout.Token);
            using var stream = tcp.GetStream();
            using var helloDocument = await CastProtocol.ReadJsonAsync(stream, typedTimeout.Token);
            var hello = helloDocument.RootElement;
            Equal(CastProtocol.FrameVersion, CastProtocol.GetInt32(hello, "frameVersion") ?? 0,
                "отправитель сообщает версию кадров");
            var format = CastAudioFormat.FromHello(hello);
            Assert(format is not null && format.IsPcm16, "метаданные PCM16 переданы в cast-hello");
            Equal(44100, format!.SampleRate, "частота звука из cast-hello");
            Equal(2, format.Channels, "каналы звука из cast-hello");
            await CastProtocol.WriteJsonAsync(stream, new CastControlFrame
            {
                Type = CastProtocol.AcceptType,
                FrameVersion = CastProtocol.FrameVersion,
                Features = CastProtocol.FeatureScreenAudio
            }, typedTimeout.Token);

            var jpegFrames = 0;
            var audioFrames = 0;
            var receivedJpegs = new List<byte[]>();
            for (var i = 0; i < 3; i++)
            {
                var payload = await CastProtocol.ReadFrameAsync(
                    stream, CastProtocol.MaxFrameBytes, typedTimeout.Token);
                Assert(payload is not null && payload.Length > 1, "получен типизированный кадр");
                if (payload![0] == CastProtocol.FrameKindJpeg)
                {
                    jpegFrames++;
                    receivedJpegs.Add(payload[1..]);
                }
                else if (payload[0] == CastProtocol.FrameKindAudioPcm16)
                {
                    audioFrames++;
                    Assert(payload.AsSpan(1).SequenceEqual(audioPcm), "PCM-кадр передан без потерь");
                }
                else
                {
                    Assert(false, "неизвестный тип медиакадра");
                }
            }

            Equal(2, jpegFrames, "получены два JPEG-кадра");
            Equal(1, audioFrames, "получен один аудиокадр");
            Assert(receivedJpegs.Any(p => p.AsSpan().SequenceEqual(frame)), "первый JPEG передан без потерь");
            Assert(receivedJpegs.Any(p => p.AsSpan().SequenceEqual(frame2)), "второй JPEG передан без потерь");
        });
        using (var typedClientCts = CancellationTokenSource.CreateLinkedTokenSource(typedTimeout.Token))
        {
            using var typedClient = await CastSenderClient.ConnectAsync(
                "127.0.0.1",
                typedPort,
                new CastHelloFrame
                {
                    SenderId = "sender",
                    SenderName = "Тест",
                    Mode = CastProtocol.ModeScreen,
                    AudioSampleRate = 44100,
                    AudioChannels = 2,
                    AudioBits = 16,
                    AudioEncoding = CastAudioFormat.Pcm16
                },
                typedClientCts.Token);
            Assert(typedClient.SupportsTypedFrames, "новый приёмник подтверждает типизированные кадры");
            Assert(typedClient.SupportsScreenAudio, "новый приёмник подтверждает приём звука");
            await Task.WhenAll(
                typedClient.SendScreenFrameAsync(frame, typedClientCts.Token),
                typedClient.SendAudioFrameAsync(audioPcm, typedClientCts.Token),
                typedClient.SendScreenFrameAsync(frame2, typedClientCts.Token));
        }

        await typedReceiver;
        typedListener.Stop();
    }

    private static async Task TestTvDiscovery(string root)
    {
        await using var pair = await StartPairAsync(
            root,
            "tvcast",
            appVersion: "1.0",
            deviceTypeB: DeviceKinds.Tv,
            castPortA: 49001,
            castPortB: 49002);
        var tv = pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId);
        Equal(DeviceKinds.Tv, tv.DeviceType, "тип устройства tv из обнаружения");
        Equal(49002, tv.CastPort, "порт трансляции телевизора из обнаружения");
        var sender = pair.B.GetPeers().Single(p => p.Id == pair.A.DeviceId);
        Equal(49001, sender.CastPort, "порт трансляции передаётся в обе стороны");
    }

    private static async Task<TestPair> StartPairAsync(
        string root,
        string label,
        TimeSpan? consentTimeout = null,
        string appVersion = "",
        string deviceTypeA = "",
        string deviceTypeB = "",
        int castPortA = 0,
        int castPortB = 0)
    {
        var caseRoot = Path.Combine(root, label);
        var inboxA = Path.Combine(caseRoot, "A", "inbox");
        var inboxB = Path.Combine(caseRoot, "B", "inbox");
        var udpA = GetFreeUdpPort();
        var udpB = GetFreeUdpPort();
        var offersA = new List<OfferRequest>();
        var offersB = new List<OfferRequest>();

        var a = new TransferCoordinator(new ConfigStore(Path.Combine(caseRoot, "A", "profile")), new CoordinatorOptions
        {
            TcpPortOverride = 0,
            UdpPortOverride = udpA,
            ExtraDiscoveryTargets = new[] { new IPEndPoint(IPAddress.Loopback, udpB) },
            AnnounceInterval = TimeSpan.FromMilliseconds(150),
            PeerTimeout = TimeSpan.FromMilliseconds(700),
            ConsentTimeout = consentTimeout ?? TimeSpan.FromSeconds(5),
            AppVersion = appVersion,
            DeviceType = deviceTypeA,
            CastPort = castPortA
        });
        var b = new TransferCoordinator(new ConfigStore(Path.Combine(caseRoot, "B", "profile")), new CoordinatorOptions
        {
            TcpPortOverride = 0,
            UdpPortOverride = udpB,
            ExtraDiscoveryTargets = new[] { new IPEndPoint(IPAddress.Loopback, udpA) },
            AnnounceInterval = TimeSpan.FromMilliseconds(150),
            PeerTimeout = TimeSpan.FromMilliseconds(700),
            ConsentTimeout = consentTimeout ?? TimeSpan.FromSeconds(5),
            AppVersion = appVersion,
            DeviceType = deviceTypeB,
            CastPort = castPortB
        });
        a.SetReceiveFolder(inboxA);
        b.SetReceiveFolder(inboxB);
        a.UpdateDisplayName("Алиса-Тест");
        b.UpdateDisplayName("Боб-Тест");

        var pair = new TestPair
        {
            A = a,
            B = b,
            Root = caseRoot,
            InboxA = inboxA,
            InboxB = inboxB,
            OffersA = offersA,
            OffersB = offersB
        };
        a.OfferReceived += req => { lock (offersA) { offersA.Add(req); } };
        b.OfferReceived += req =>
        {
            lock (offersB) { offersB.Add(req); }
            var decision = pair.HandlerB(req);
            b.RespondToOffer(req.TransferId, decision.Accept, decision.Remember);
        };

        try
        {
            a.Start();
            b.Start();
            await WaitUntilAsync(
                () => a.GetPeers().Any(p => p.Id == b.DeviceId && p.IsOnline) &&
                      b.GetPeers().Any(p => p.Id == a.DeviceId && p.IsOnline),
                "оба компьютера видят друг друга");
            return pair;
        }
        catch
        {
            a.Dispose();
            b.Dispose();
            throw;
        }
    }

    private static async Task TestDiscovery(string root)
    {
        await using var pair = await StartPairAsync(root, "discovery");
        var aSeesB = pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId);
        Equal("Боб-Тест", aSeesB.Name, "имя из обнаружения");
        Equal("127.0.0.1", aSeesB.IpAddress, "IP из обнаружения");
        Assert(aSeesB.IsOnline, "компьютер в сети");

        var seenRenamed = false;
        pair.A.PeersChanged += peers => seenRenamed |= peers.Any(p => p.Id == pair.B.DeviceId && p.Name == "Боб-Новый");
        pair.B.UpdateDisplayName("Боб-Новый");
        await WaitUntilAsync(() => pair.A.GetPeers().Any(p => p.Id == pair.B.DeviceId && p.Name == "Боб-Новый"), "новое имя дошло через discovery");

        pair.B.Dispose();
        await WaitUntilAsync(() => !pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId).IsOnline, "ушедший компьютер помечен офлайн");
        var offline = pair.A.GetPeers().Single(p => p.Id == pair.B.DeviceId);
        Assert(!offline.IsOnline, "офлайн-состояние сохраняется в списке для индикации");
    }

    private sealed class SnapshotLog
    {
        private readonly object _gate = new();
        public Dictionary<string, List<TransferSnapshot>> Items { get; } = new();
        public void Add(TransferSnapshot snapshot)
        {
            lock (_gate)
            {
                if (!Items.TryGetValue(snapshot.Id, out var list))
                {
                    list = new List<TransferSnapshot>();
                    Items[snapshot.Id] = list;
                }

                list.Add(snapshot);
            }
        }

        public List<TransferSnapshot> Get(string id)
        {
            lock (_gate)
            {
                return Items.TryGetValue(id, out var list) ? list.ToList() : new List<TransferSnapshot>();
            }
        }
    }

    private static TransferSnapshot Latest(TransferCoordinator coordinator, string id) =>
        coordinator.GetTransferSnapshots().Single(t => t.Id == id);

    private static Task WaitForStatusAsync(TransferCoordinator coordinator, string id, TransferStatus status, int timeoutMs = 15000) =>
        WaitUntilAsync(
            () => coordinator.GetTransferSnapshots().FirstOrDefault(t => t.Id == id)?.Status == status,
            $"статус {status} у {id}",
            timeoutMs);

    private static StagedGroup CreateTransferSources(string caseRoot, string name, int largeBytes = 96 * 1024 * 1024)
    {
        var sourceRoot = Path.Combine(caseRoot, "source", name);
        var folder = Path.Combine(sourceRoot, "Посылка");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        var rng = new Random(12345);

        var photo = new byte[128 * 1024 + 77];
        rng.NextBytes(photo);
        File.WriteAllBytes(Path.Combine(folder, "photo.jpg"), photo);

        var large = new byte[largeBytes];
        rng.NextBytes(large);
        File.WriteAllBytes(Path.Combine(folder, "sub", "data.bin"), large);
        File.WriteAllBytes(Path.Combine(folder, "empty.txt"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(folder, "заметка.txt"), "Привет, Рядом!\n", new UTF8Encoding(false));

        var staged = Stager.StagePaths(new[] { folder });
        Equal(1, staged.Groups.Count, "одна папка добавлена в отправку");
        Equal(0, staged.Warnings.Count, "нет предупреждений при добавлении");
        return staged.Groups[0];
    }

    private static async Task TestMainTransferFlow(string root)
    {
        await using var pair = await StartPairAsync(root, "main");
        Directory.CreateDirectory(Path.Combine(pair.InboxB, "Посылка"));
        var existing = Path.Combine(pair.InboxB, "Посылка", "photo.jpg");
        File.WriteAllText(existing, "старый файл");

        var group = CreateTransferSources(pair.Root, "batch1");
        var sourceHashes = group.Files.ToDictionary(
            f => f.RelativePath,
            f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.SourcePath))),
            StringComparer.OrdinalIgnoreCase);

        var logA = new SnapshotLog();
        var logB = new SnapshotLog();
        pair.A.TransfersChanged += logA.Add;
        pair.B.TransfersChanged += logB.Add;

        var id = pair.A.BeginSend(pair.B.DeviceId, group.Files);
        await WaitForStatusAsync(pair.B, id, TransferStatus.Completed);
        await WaitForStatusAsync(pair.A, id, TransferStatus.Completed);
        await Task.Delay(100);

        var aLatest = Latest(pair.A, id);
        var bLatest = Latest(pair.B, id);
        Equal(TransferDirection.Outgoing, aLatest.Direction, "направление у отправителя");
        Equal(TransferDirection.Incoming, bLatest.Direction, "направление у получателя");
        Equal(group.TotalSize, aLatest.BytesTransferred, "отправлено байт");
        Equal(group.TotalSize, bLatest.BytesTransferred, "принято байт");
        Equal(Path.GetFullPath(pair.InboxB), bLatest.SavedFolder, "папка сохранения");
        Equal(group.Files.Count, aLatest.Files.Count, "количество файлов");
        var outgoingLocalPaths = aLatest.LocalFilePaths ?? Array.Empty<string>();
        var incomingLocalPaths = bLatest.LocalFilePaths ?? Array.Empty<string>();
        Equal(group.Files.Count, outgoingLocalPaths.Count, "отправитель знает локальные пути всех файлов");
        Equal(group.Files.Count, incomingLocalPaths.Count, "получатель знает пути сохранённых файлов");
        for (var i = 0; i < group.Files.Count; i++)
        {
            Equal(group.Files[i].SourcePath, outgoingLocalPaths[i], "локальный путь отправителя для открытия файла");
            var relative = group.Files[i].RelativePath;
            var expectedDestination = relative == "Посылка/photo.jpg"
                ? Path.Combine(pair.InboxB, "Посылка", "photo (1).jpg")
                : Path.Combine(pair.InboxB, relative.Replace('/', Path.DirectorySeparatorChar));
            Equal(expectedDestination, incomingLocalPaths[i], "итоговый путь получателя с учётом конфликта имён");
            Assert(File.Exists(incomingLocalPaths[i]), "файл по пути для открытия существует");
        }

        var updates = logA.Get(id);
        Assert(updates.Count >= 4, $"должно быть несколько обновлений прогресса, было {updates.Count}");
        var activeUpdates = updates.Where(u => u.Status == TransferStatus.Active).Select(u => u.BytesTransferred).ToList();
        Assert(activeUpdates.Zip(activeUpdates.Skip(1), (x, y) => y >= x).All(ok => ok), "прогресс не должен уменьшаться");
        Assert(activeUpdates.Count > 2, $"прогресс приходил частями, а не только в конце (обновлений: {string.Join(", ", activeUpdates)})");
        Assert(updates.First().Status == TransferStatus.Waiting, "сначала ожидание подтверждения");
        Assert(updates.Last().Status == TransferStatus.Completed, "финальный статус — доставлено");

        Equal("старый файл", File.ReadAllText(existing), "существующий файл не перезаписан");
        var replacedName = Path.Combine(pair.InboxB, "Посылка", "photo (1).jpg");
        Assert(File.Exists(replacedName), "новый файл с конфликтующим именем получил суффикс (1)");
        Equal(sourceHashes["Посылка/photo.jpg"], Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(replacedName))), "содержимое photo.jpg");
        Equal(sourceHashes["Посылка/sub/data.bin"], Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(pair.InboxB, "Посылка", "sub", "data.bin")))), "содержимое data.bin");
        Equal(sourceHashes["Посылка/empty.txt"], Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(pair.InboxB, "Посылка", "empty.txt")))), "пустой файл");
        Equal(sourceHashes["Посылка/заметка.txt"], Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(pair.InboxB, "Посылка", "заметка.txt")))), "кириллическое имя и содержимое");
        Assert(!Directory.Exists(Path.Combine(pair.InboxB, ".ryadom-temp")) || !Directory.EnumerateFileSystemEntries(Path.Combine(pair.InboxB, ".ryadom-temp")).Any(), "временные файлы убраны");
        Assert(Directory.EnumerateFiles(pair.InboxB, "*", SearchOption.AllDirectories).All(f => !f.EndsWith(".part")), "не осталось .part файлов");
    }

    private static async Task TestTrustFlow(string root)
    {
        await using var pair = await StartPairAsync(root, "trust");
        var group = CreateTransferSources(pair.Root, "batch2", 256 * 1024);

        // 1. Обычный отказ.
        pair.HandlerB = _ => (false, false);
        var declinedId = pair.A.BeginSend(pair.B.DeviceId, group.Files);
        await WaitForStatusAsync(pair.A, declinedId, TransferStatus.Declined);
        await WaitForStatusAsync(pair.B, declinedId, TransferStatus.Declined);
        Assert(!Directory.EnumerateFiles(pair.InboxB, "*", SearchOption.AllDirectories).Any(), "после отказа файлы не сохранены");
        Equal(1, pair.OffersB.Count, "получатель получил запрос на подтверждение");

        // 2. Приём с запоминанием доверия.
        pair.HandlerB = _ => (true, true);
        var rememberedId = pair.A.BeginSend(pair.B.DeviceId, group.Files);
        await WaitForStatusAsync(pair.A, rememberedId, TransferStatus.Completed);
        await WaitForStatusAsync(pair.B, rememberedId, TransferStatus.Completed);
        Assert(pair.B.GetTrustedDevices().Any(d => d.DeviceId == pair.A.DeviceId), "компьютер добавлен в доверенные");
        Equal(2, pair.OffersB.Count, "второй запрос тоже спрашивал подтверждение");
        var offersBeforeAuto = pair.OffersB.Count;

        // 3. С доверенного компьютера — без вопроса, даже если обработчик сказал бы «отклонить».
        pair.HandlerB = _ => (false, false);
        var autoId = pair.A.BeginSend(pair.B.DeviceId, group.Files);
        await WaitForStatusAsync(pair.A, autoId, TransferStatus.Completed);
        await WaitForStatusAsync(pair.B, autoId, TransferStatus.Completed);
        Equal(offersBeforeAuto, pair.OffersB.Count, "доверенный компьютер не показывает окно подтверждения");

        // 4. Отзыв доверия возвращает подтверждения.
        pair.B.SetTrusted(pair.A.DeviceId, "Алиса-Тест", false);
        Assert(!pair.B.GetTrustedDevices().Any(d => d.DeviceId == pair.A.DeviceId), "доверие отозвано");
        var afterRevoke = pair.A.BeginSend(pair.B.DeviceId, group.Files);
        await WaitForStatusAsync(pair.A, afterRevoke, TransferStatus.Declined);
        Equal(offersBeforeAuto + 1, pair.OffersB.Count, "после отзыва снова спрашиваем подтверждение");
    }

    private static async Task TestCancelAndTimeout(string root)
    {
        var caseRoot = Path.Combine(root, "cancel");
        var inboxA = Path.Combine(caseRoot, "A", "inbox");
        var inboxB = Path.Combine(caseRoot, "B", "inbox");
        var udpA = GetFreeUdpPort();
        var udpB = GetFreeUdpPort();
        var group = CreateTransferSources(caseRoot, "batch3", 32 * 1024);
        var a = new TransferCoordinator(new ConfigStore(Path.Combine(caseRoot, "A", "profile")), new CoordinatorOptions
        {
            TcpPortOverride = 0, UdpPortOverride = udpA,
            ExtraDiscoveryTargets = new[] { new IPEndPoint(IPAddress.Loopback, udpB) },
            AnnounceInterval = TimeSpan.FromMilliseconds(150), PeerTimeout = TimeSpan.FromMilliseconds(700),
            ConsentTimeout = TimeSpan.FromMilliseconds(900)
        });
        var b = new TransferCoordinator(new ConfigStore(Path.Combine(caseRoot, "B", "profile")), new CoordinatorOptions
        {
            TcpPortOverride = 0, UdpPortOverride = udpB,
            ExtraDiscoveryTargets = new[] { new IPEndPoint(IPAddress.Loopback, udpA) },
            AnnounceInterval = TimeSpan.FromMilliseconds(150), PeerTimeout = TimeSpan.FromMilliseconds(700),
            ConsentTimeout = TimeSpan.FromMilliseconds(900)
        });
        a.SetReceiveFolder(inboxA);
        b.SetReceiveFolder(inboxB);
        var seenByB = new ConcurrentQueue<OfferRequest>();
        b.OfferReceived += req => seenByB.Enqueue(req);
        try
        {
            a.Start();
            b.Start();
            await WaitUntilAsync(
                () => a.GetPeers().Any(p => p.Id == b.DeviceId && p.IsOnline) &&
                      b.GetPeers().Any(p => p.Id == a.DeviceId && p.IsOnline),
                "компьютеры видят друг друга (cancel)");

            var id = a.BeginSend(b.DeviceId, group.Files);
            await WaitUntilAsync(() => seenByB.Any(r => r.TransferId == id), "получатель получил предложение");
            a.CancelTransfer(id);
            await WaitForStatusAsync(a, id, TransferStatus.Canceled, 2000);
            await WaitForStatusAsync(b, id, TransferStatus.Declined, 3000);
            var bState = Latest(b, id);
            Assert(bState.Message is not null && bState.Message.Contains("ожидания", StringComparison.OrdinalIgnoreCase), "тайм-аут согласия отмечен");
            Assert(!Directory.EnumerateFiles(inboxB, "*", SearchOption.AllDirectories).Any(), "после отмены ничего не сохранено");

            // Явный отказ через RespondToOffer.
            var id2 = a.BeginSend(b.DeviceId, group.Files);
            await WaitUntilAsync(() => seenByB.Any(r => r.TransferId == id2), "получатель получил второе предложение");
            Assert(b.RespondToOffer(id2, false, false), "ответ на предложение принят");
            Assert(!b.RespondToOffer(id2, false, false), "повторный ответ на то же предложение игнорируется");
            await WaitForStatusAsync(a, id2, TransferStatus.Declined, 3000);
            await WaitForStatusAsync(b, id2, TransferStatus.Declined, 3000);
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    private static async Task<JsonDocument> ReadFrameAsync(NetworkStream stream, CancellationToken token) =>
        await Wire.ReadAsync(stream, Wire.MaxControlBytes, token);

    private static Task<OfferFrame> MakeSignedOfferAsync(
        string? deviceId,
        string? privateKey,
        string relativePath,
        long size,
        string senderName = "Злоумышленник")
    {
        var identity = privateKey is null ? IdentityCrypto.Create() : (DeviceId: deviceId!, PrivateKey: privateKey);
        var files = new List<TransferFile> { new() { RelativePath = relativePath, Size = size } };
        var transferId = Guid.NewGuid().ToString("N");
        return Task.FromResult(new OfferFrame
        {
            TransferId = transferId,
            SenderId = identity.DeviceId,
            SenderName = senderName,
            SenderPublicKey = IdentityCrypto.GetPublicKeyBase64(identity.PrivateKey),
            Files = files,
            TotalSize = size,
            Signature = IdentityCrypto.Sign(identity.PrivateKey, IdentityCrypto.BuildOfferPayload(transferId, identity.DeviceId, senderName, files))
        });
    }

    private static async Task TestMaliciousOffers(string root)
    {
        await using var pair = await StartPairAsync(root, "malicious");
        var timeout = TimeSpan.FromSeconds(5);

        // 1. Path traversal с валидной подписью.
        var traversal = await MakeSignedOfferAsync(null, null, "../outside.txt", 4);
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, pair.B.TcpPort);
            using var stream = client.GetStream();
            using var cts = new CancellationTokenSource(timeout);
            await Wire.WriteAsync(stream, traversal, cts.Token);
            using var response = await ReadFrameAsync(stream, cts.Token);
            Equal("error", Wire.MessageType(response.RootElement), "path traversal должен быть отклонён");
        }

        await Task.Delay(150);
        Assert(!File.Exists(Path.Combine(pair.InboxB, "..", "outside.txt")), "файл не записан за пределы папки приёма");
        Assert(!File.Exists(Path.Combine(pair.Root, "outside.txt")), "файл не записан рядом с папкой приёма");

        // 2. Подмена доверенного идентификатора: ключ не совпадает с ID.
        pair.B.SetTrusted(pair.A.DeviceId, "Алиса-Тест", true);
        var attacker = IdentityCrypto.Create();
        var spoofed = await MakeSignedOfferAsync(pair.A.DeviceId, attacker.PrivateKey, "spoofed.txt", 4);
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, pair.B.TcpPort);
            using var stream = client.GetStream();
            using var cts = new CancellationTokenSource(timeout);
            await Wire.WriteAsync(stream, spoofed, cts.Token);
            using var response = await ReadFrameAsync(stream, cts.Token);
            Equal("error", Wire.MessageType(response.RootElement), "подмена ключа доверенного устройства должна быть отклонена");
        }

        await Task.Delay(150);
        Assert(!File.Exists(Path.Combine(pair.InboxB, "spoofed.txt")), "подменённый файл не сохранён");
    }

    private static async Task TestIntegrityFailure(string root)
    {
        await using var pair = await StartPairAsync(root, "integrity");
        pair.HandlerB = _ => (true, false);

        var offer = await MakeSignedOfferAsync(null, null, "corrupted.bin", 4096);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, pair.B.TcpPort);
        using var stream = client.GetStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await Wire.WriteAsync(stream, offer, cts.Token);

        // accept + progress frames come from the receiver; wait until accepted.
        var accepted = false;
        while (!accepted)
        {
            using var doc = await ReadFrameAsync(stream, cts.Token);
            accepted = Wire.MessageType(doc.RootElement) == "accept";
        }

        var garbage = new byte[4096];
        RandomNumberGenerator.Fill(garbage);
        await stream.WriteAsync(garbage, cts.Token);
        var wrongHash = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 }));
        await Wire.WriteAsync(stream, new FinishFrame { Hashes = new List<string> { wrongHash } }, cts.Token);

        string? errorMessage = null;
        try
        {
            while (true)
            {
                using var doc = await ReadFrameAsync(stream, cts.Token);
                var type = Wire.MessageType(doc.RootElement);
                if (type == "error")
                {
                    errorMessage = Wire.OptionalString(doc.RootElement, "message");
                    break;
                }

                if (type == "complete")
                {
                    break;
                }
            }
        }
        catch (IOException)
        {
            // The receiver may close the connection immediately after sending the error.
        }

        await Task.Delay(250);
        Assert(errorMessage is not null && errorMessage.Contains("сумм", StringComparison.OrdinalIgnoreCase), "получатель сообщил о несовпадении контрольной суммы");
        Assert(!File.Exists(Path.Combine(pair.InboxB, "corrupted.bin")), "повреждённый файл не сохранён");
        var tempRoot = Path.Combine(pair.InboxB, ".ryadom-temp");
        Assert(!Directory.Exists(tempRoot) || !Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories).Any(), "временные данные удалены после ошибки");
    }

    private static async Task TestReceiverCancel(string root)
    {
        await using var pair = await StartPairAsync(root, "receiver-cancel");
        pair.HandlerB = _ => (true, false);

        var offer = await MakeSignedOfferAsync(null, null, "slow.bin", 1024 * 1024);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, pair.B.TcpPort);
        using var stream = client.GetStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await Wire.WriteAsync(stream, offer, cts.Token);

        var accepted = false;
        while (!accepted)
        {
            using var doc = await ReadFrameAsync(stream, cts.Token);
            accepted = Wire.MessageType(doc.RootElement) == "accept";
        }

        // Send a small prefix and leave the rest unsent, so the receiver stays Active.
        await stream.WriteAsync(new byte[64 * 1024], cts.Token);
        await Task.Delay(220);
        await stream.WriteAsync(new byte[64 * 1024], cts.Token);
        await WaitUntilAsync(
            () => pair.B.GetTransferSnapshots().FirstOrDefault(t => t.Id == offer.TransferId)?.BytesTransferred > 0,
            "получатель начал принимать данные");
        pair.B.CancelTransfer(offer.TransferId);
        await WaitForStatusAsync(pair.B, offer.TransferId, TransferStatus.Canceled, 3000);

        string? cancelMessage = null;
        try
        {
            while (cancelMessage is null)
            {
                using var doc = await ReadFrameAsync(stream, cts.Token);
                if (Wire.MessageType(doc.RootElement) == "cancel")
                {
                    cancelMessage = Wire.OptionalString(doc.RootElement, "message");
                }
            }
        }
        catch (IOException)
        {
        }

        Assert(cancelMessage is not null && cancelMessage.Contains("отменил", StringComparison.OrdinalIgnoreCase), "отправитель получил уведомление об отмене");
        await Task.Delay(350);
        Assert(!File.Exists(Path.Combine(pair.InboxB, "slow.bin")), "отменённый файл не сохранён");
        var tempRoot = Path.Combine(pair.InboxB, ".ryadom-temp");
        Assert(!Directory.Exists(tempRoot) || !Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories).Any(), "временные данные отменённого приёма удалены");
    }
}

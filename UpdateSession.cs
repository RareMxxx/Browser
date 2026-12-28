using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace L1Browser;

internal enum UpdatePhase { Idle, Checking, Downloading, Installing, Restoring }

// One session per browser process. Only the dispatcher mutates UI state. Closing settings detaches the view.
internal sealed class UpdateSession(HttpClient client, PackageKind kind, string current, Version installed) : IDisposable
{
    internal static UpdateSession Shared { get; } = new(ReleaseUpdater.Client, ReleaseUpdater.Kind,
        Environment.ProcessPath ?? "", Version.Parse(ReleaseUpdater.VersionText));

    private static string LastCheckFile => Path.Combine(App.DataFolder, "update-check.utc");
    private CancellationTokenSource? _cancel;
    private UpdatePackage? _staged;
    private ExecutableBackup? _backup;
    private bool _disposed;

    internal event Action? Changed;
    internal BrowserRelease? Release { get; private set; }
    internal DateTimeOffset? LastCheck { get; private set; } = ReadLastCheck();
    internal UpdatePhase Phase { get; private set; }
    internal long Received { get; private set; }
    internal string Message { get; private set; } = "Проверьте наличие обновлений на GitHub.";
    internal bool Failed { get; private set; }
    internal bool Busy => Phase != UpdatePhase.Idle;
    internal bool CommitInProgress => Phase is UpdatePhase.Installing or UpdatePhase.Restoring;
    internal bool CanCancel => Phase is UpdatePhase.Checking or UpdatePhase.Downloading || !Busy && Ready;
    internal bool Ready => _staged != null;
    internal bool Applied { get; private set; }
    internal bool CanRestore => _backup != null;
    internal bool Available => Release?.Version > installed && !Applied;

    private static DateTimeOffset? ReadLastCheck()
    {
        try
        {
            if (new FileInfo(LastCheckFile).Length <= 64 &&
                long.TryParse(File.ReadAllText(LastCheckFile), out long seconds))
                return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    private static void Remember(DateTimeOffset checkedAt)
    {
        var temp = LastCheckFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(App.DataFolder);
            using (var stream = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write)))
                stream.Write(checkedAt.ToUnixTimeSeconds());
            File.Move(temp, LastCheckFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { ReleaseUpdater.Cleanup(temp); }
    }

    private void Start(UpdatePhase phase, string message)
    {
        Failed = false;
        Message = message;
        Phase = phase;
        Received = 0;
        Changed?.Invoke();
    }

    private void Finish()
    {
        Phase = UpdatePhase.Idle;
        _cancel = null;
        if (!_disposed) Changed?.Invoke();
    }

    internal void CredentialsChanged()
    {
        if (Busy || Applied) return;
        Discard();
        Release = null;
        Start(UpdatePhase.Idle, "Проверьте обновления с новыми настройками доступа.");
    }

    internal async Task CheckAsync()
    {
        if (_disposed || Busy || Ready || Applied) return;
        Release = null;
        using var cancel = _cancel = new();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        Start(UpdatePhase.Checking, "Проверяю стабильный релиз на GitHub…");
        try
        {
            var result = await Task.Run(() => ReleaseUpdater.LatestAsync(client, kind, timeout.Token), timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            Release = result;
            Message = Available ? $"Доступна версия {result.Version}."
                : result.Version == installed ? "Установлена последняя стабильная версия."
                : "Установленная версия новее последнего релиза.";
        }
        catch (Exception ex) { Fail(ex, cancel.IsCancellationRequested); }
        finally
        {
            if (!cancel.IsCancellationRequested)
            {
                var checkedAt = DateTimeOffset.UtcNow;
                LastCheck = checkedAt;
                await Task.Run(() => Remember(checkedAt));
            }
            Finish();
        }
    }

    internal async Task DownloadAsync()
    {
        if (_disposed || Busy || !Available || Ready || Release is not { } release) return;
        using var cancel = _cancel = new();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var progress = new Progress<long>(received =>
        {
            if (_cancel != cancel || cancel.IsCancellationRequested) return;
            Received = received;
            if (received == release.Package.Size) Message = "Проверяю SHA-256 и содержимое пакета…";
            Changed?.Invoke();
        });
        Start(UpdatePhase.Downloading, "Скачиваю обновление…");
        try
        {
            _staged = await Task.Run(() => UpdatePackage.StageAsync(client, release, current, progress, timeout.Token), timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            Message = "Пакет проверен. Подтвердите установку.";
        }
        catch (Exception ex)
        {
            Discard();
            Fail(ex, cancel.IsCancellationRequested);
        }
        finally { Finish(); }
    }

    internal void Cancel()
    {
        if (!CanCancel) return;
        if (Busy) _cancel?.Cancel();
        else
        {
            Discard();
            Start(UpdatePhase.Idle, "Установка отменена. Загруженный пакет удалён.");
        }
    }

    private void Discard()
    {
        _staged?.Dispose();
        _staged = null;
    }

    internal async Task<bool> InstallAsync(Func<bool> save, Action<ProcessStartInfo> launch)
    {
        if (_disposed || Busy || !Available || _staged is not { } package) return false;
        if (!save())
        {
            Message = "Сеанс не сохранён. Проверьте доступ к папке профиля и повторите установку.";
            Failed = true;
            Changed?.Invoke();
            return false;
        }
        Start(UpdatePhase.Installing, "Проверяю файлы перед установкой…");
        try
        {
            _backup = await Task.Run(() => package.Apply(launch));
            Applied = true;
            Message = _backup == null ? "Установщик запущен."
                : $"Версия {Release!.Version} готова к перезапуску. До выхода можно отменить замену. Копия рядом с программой — {Path.GetFileName(_backup.FileName)}.";
            return true;
        }
        catch (Exception ex) { Fail(ex); return false; }
        finally { Discard(); Finish(); }
    }

    internal async Task RestoreAsync()
    {
        if (_disposed || Busy || _backup is not { } backup) return;
        Start(UpdatePhase.Restoring, "Восстанавливаю предыдущую версию…");
        try
        {
            await Task.Run(() => UpdatePackage.Restore(current, backup));
            _backup = null;
            Applied = false;
            Message = $"Восстановлена версия {installed}.";
        }
        catch (Exception ex) { Fail(ex); }
        finally { Finish(); }
    }

    private void Fail(Exception ex, bool cancelled = false)
    {
        Failed = !cancelled;
        Message = cancelled ? "Операция отменена." : ex switch
        {
            OperationCanceledException => "Время ожидания истекло. Повторите попытку.",
            HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                "Исчерпан лимит запросов GitHub. Повторите проверку позже.",
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
                "GitHub отклонил запрос. Проверьте права доступа или удалите устаревший токен.",
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } =>
                "Релиз не найден. Для закрытого репозитория укажите токен с доступом на чтение.",
            HttpRequestException { StatusCode: null } => "Нет соединения с GitHub. Проверьте интернет и повторите попытку.",
            HttpRequestException => "Сервер GitHub недоступен. Повторите попытку позже.",
            CryptographicException => "Не удалось прочитать токен. Удалите или сохраните его заново.",
            InvalidDataException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException =>
                Phase == UpdatePhase.Checking ? "Нет корректного стабильного релиза с проверяемым пакетом."
                : "Размер, SHA-256, формат или версия пакета не прошли проверку. Установка отменена.",
            Win32Exception => "Не удалось запустить Windows Installer. Браузер останется открытым.",
            UpdateConflictException => "Файл браузера или его копия изменились либо заняты другим обновлением. Замена отменена.",
            IOException or UnauthorizedAccessException => "Проверьте доступ к файлам браузера и свободное место.",
            _ => "Не удалось завершить обновление. Повторите проверку."
        };
    }

    public void Dispose()
    {
        _disposed = true;
        _cancel?.Cancel();
        if (!CommitInProgress) Discard();
        Changed = null;
    }
}

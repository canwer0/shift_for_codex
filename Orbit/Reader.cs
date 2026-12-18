using System.Text;
namespace Orbit;

static class Reader
{
    public static async Task<Usage> Read(string cli, Profile profile, CancellationToken stop,
        Action<Usage>? signedIn = null)
    {
        if (!Directory.Exists(profile.Home)) return new(State.SignIn);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(24));
        var ct = timeout.Token;
        var start = Desktop.EnvironmentFor(cli, profile);
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardOutputEncoding = start.StandardInputEncoding = new UTF8Encoding(false);
        start.ArgumentList.Add("app-server");
        using var process = new Process { StartInfo = start };
        string? email = null, plan = null;
        bool running = false;
        async Task Send(object payload) =>
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(payload).AsMemory(), ct);
        async Task<JsonElement> Request(int id, string method, object args)
        {
            await Send(new { id, method, @params = args });
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith('{')) continue;
                using var message = JsonDocument.Parse(line);
                var root = message.RootElement;
                if (root.Number("id") != id || root.Text("method") != null) continue;
                if (root.Child("error").ValueKind == JsonValueKind.Object)
                    throw new IOException("Codex отклонил запрос " + method);
                return root.Child("result").Clone();
            }
            throw new IOException("Нет ответа от Codex");
        }
        try
        {
            running = process.Start();
            process.BeginErrorReadLine();
            await Request(1, "initialize", new { clientInfo = new { name = "orbit", title = "Orbit", version = "1.0.0" } });
            await Send(new { method = "initialized" });
            var account = (await Request(2, "account/read", new { refreshToken = false })).Child("account");
            if (account.ValueKind == JsonValueKind.Null) return new(State.SignIn);
            if (account.Text("type") != "chatgpt") return new(State.Other);
            email = account.Text("email");
            plan = account.Text("planType");
            signedIn?.Invoke(new(State.Checking, email, plan));
            var result = await Request(3, "account/rateLimits/read", new { });
            return Usage.Parse(result, email, plan);
        }
        catch (Exception ex)
        {
            return new(State.Unknown, email, plan, Error: ex is OperationCanceledException ?
                "Истекло время ожидания Codex" : ex is IOException ? ex.Message : "Не удалось запустить Codex App Server");
        }
        finally
        {
            if (running)
            {
                try
                {
                    process.StandardInput.Close();
                    using var grace = new CancellationTokenSource(1200);
                    await process.WaitForExitAsync(grace.Token);
                }
                catch { try { if (!process.HasExited) process.Kill(); } catch { } }
            }
        }
    }
}

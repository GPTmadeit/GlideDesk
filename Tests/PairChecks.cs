using GlideDesk;

static class PairChecks
{
    public static async Task Run(Action<bool, string> expect, Func<Func<bool>, string, Task> until)
    {
        var dir = Directory.CreateTempSubdirectory("gd-pair-");
        var hostDir = Path.Combine(dir.FullName, "a"); var peerDir = Path.Combine(dir.FullName, "b");
        int asks = 0;
        Session Make(bool host, PairStore store) => new(host, new Options(), (q, ct) =>
        {
            Interlocked.Increment(ref asks);
            q.Launch = false;
            return Task.FromResult(true);
        }, () => Task.FromResult<string?>(null), _ => Task.CompletedTask, () => new Fake(), store);

        var a = new PairStore(hostDir); var b = new PairStore(peerDir);
        var host = Make(true, a); var client = Make(false, b);
        var jobs = new List<Task>();
        try
        {
            jobs.Add(Task.Run(() => host.Run("127.0.0.1")));
            await until(() => host.Status.StartsWith("Listening"), "remembered host starts");
            jobs.Add(Task.Run(() => client.Run("127.0.0.1")));
            await until(() => host.Snapshot().Count == 1 && client.Snapshot().Count == 1, "pair on first connection");
            expect(asks == 2 && a.Current.Resume && b.Current.Resume, "two explicit initial approvals");
            host.Reposition(host.Snapshot().Values.Single(), Edge.Bottom);
            host.Stop();
            await jobs[0];
            await until(() => client.Snapshot().Count == 0, "loss detected");
            a = new PairStore(hostDir); host = Make(true, a);
            jobs.Add(Task.Run(() => host.Run("", true)));
            await until(() => host.Snapshot().ContainsKey(Edge.Bottom) && client.Snapshot().Count == 1, "host restart restores placement");
            client.Stop(); await jobs[1];
            await until(() => host.Snapshot().Count == 0, "previous peer disconnected");
            b = new PairStore(peerDir); client = Make(false, b);
            jobs.Add(Task.Run(() => client.Run("", true)));
            await until(() => host.Snapshot().ContainsKey(Edge.Bottom) && client.Snapshot().Count == 1, "client restart restores trust");
            expect(asks == 2, "no repeated approval after both restarts");
            var old = a.Current.Devices.Single();
            host.Forget(old);
            await until(() => client.Snapshot().Count == 0, "forget closes active connection");
            await Task.Delay(1900);
            expect(host.Snapshot().Count == 0 && asks == 2 && !new PairStore(hostDir).Current.Resume,
                "forgotten device cannot reconnect automatically");
            host.Stop(); await jobs[2];
            host = Make(true, new PairStore(Path.Combine(dir.FullName, "replacement")));
            jobs.Add(Task.Run(() => host.Run("127.0.0.1")));
            await until(() => host.Status.StartsWith("Listening"), "replacement host started");
            await Task.Delay(4500);
            expect(asks == 2 && client.Snapshot().Count == 0, "changed identity at saved IP denied");
        }
        finally
        {
            host.Stop(); client.Stop();
            await Task.WhenAll(jobs).WaitAsync(TimeSpan.FromSeconds(8));
            foreach (var sub in dir.GetDirectories())
            {
                foreach (var f in sub.GetFiles()) f.Delete();
                sub.Delete();
            }
            dir.Delete();
        }
    }
}

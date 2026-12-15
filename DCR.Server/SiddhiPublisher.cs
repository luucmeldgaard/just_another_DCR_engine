using System.Net.Http.Json;
using System.Threading.Channels;

namespace DCR.Server
{
    /* Sends what happens in the graphs to Siddhi (the direction PAIS -> CEP).
     *
     * The graphs must never wait for Siddhi: an event is put in a queue and the
     * call returns at once. A background task sends the queue in order. If
     * Siddhi is not running, the events are dropped and the program works on
     * its own as usual.
     */
    public sealed class SiddhiPublisher
    {
        private readonly Channel<ProcessEvent> queue = Channel.CreateUnbounded<ProcessEvent>();
        private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(5) };
        private bool reachable = true;

        public string Url { get; }

        public SiddhiPublisher(string url)
        {
            Url = url;
            _ = Task.Run(SendQueueAsync);
        }

        public void Publish(ProcessEvent processEvent)
        {
            queue.Writer.TryWrite(processEvent);
        }

        private async Task SendQueueAsync()
        {
            await foreach (ProcessEvent e in queue.Reader.ReadAllAsync())
            {
                // The names are the attributes of DcrStream in the Siddhi app.
                var body = new
                {
                    process = e.Process,
                    key = e.Key,
                    graph_id = e.GraphId,
                    graph = e.Graph,
                    activity = e.Activity,
                    role = e.Role,
                    status = e.Status,
                    error = e.Error,
                    request_id = e.RequestId,
                    timestamp = e.Timestamp,
                    parent = e.Parent,
                    data = e.Data,
                };

                try
                {
                    using HttpResponseMessage response = await http.PostAsJsonAsync(Url, body);
                    response.EnsureSuccessStatusCode();
                    if (!reachable) Console.WriteLine($"[Siddhi] Reachable again at {Url}");
                    reachable = true;
                }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
                {
                    // Only said once, so a program running without Siddhi does not fill the console.
                    if (reachable) Console.WriteLine($"[Siddhi] Not reachable at {Url}, events are not sent: {error.Message}");
                    reachable = false;
                }
            }
        }
    }
}

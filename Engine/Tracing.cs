using System.Collections.Generic;
using AutoOrders.Domain;

namespace AutoOrders.Engine
{
    public sealed class ListTracer : ITracer
    {
        public readonly List<string> Entries = new List<string>();
        public void Info(string msg) => Entries.Add("[INFO] " + msg);
        public void Warn(string msg) => Entries.Add("[WARN] " + msg);
    }

    public class WatchTracer : ITracer
    {
        private readonly string _eanToWatch;
        private readonly List<string> _entries = new List<string>();

        public WatchTracer(string eanToWatch)
        {
            _eanToWatch = eanToWatch;
        }

        public void Info(string message) => Add("INFO", message);
        public void Warn(string message) => Add("WARN", message);
        public void Error(string message) => Add("ERR", message);

        private void Add(string level, string message)
        {
            if (string.IsNullOrEmpty(_eanToWatch) || message.Contains(_eanToWatch))
                _entries.Add($"[{level}] {message}");
        }

        public IEnumerable<string> Entries => _entries;
    }

}

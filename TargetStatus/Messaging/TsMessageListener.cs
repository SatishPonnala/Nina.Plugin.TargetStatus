using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using Nina.Plugin.TargetStatus.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.Messaging {

    public enum TsEventKind {
        TargetStart,      // every planning cycle (TargetScheduler-TargetStart, and -NewTargetStart)
        WaitStart,        // TS is waiting; target is the *next* target
        TargetComplete,   // a target finished all its plans
        ContainerStopped  // the TS container stopped
    }

    public sealed class TsEvent : EventArgs {
        public TsEventKind Kind { get; init; }
        public CurrentTarget Target { get; init; }   // set for TargetStart and (optionally) WaitStart only
        public DateTime? WaitUntil { get; init; }
        public DateTime? TargetEndTime { get; init; }
        /// <summary>TargetScheduler-NewTargetStart: TS switched to a different target (not just a new planning cycle).</summary>
        public bool IsNewTarget { get; init; }
    }

    /// <summary>
    /// Subscribes to Target Scheduler's IMessageBroker topics. Never lets an exception escape into the broker.
    /// </summary>
    public sealed class TsMessageListener : ISubscriber, IDisposable {
        public static readonly Guid TargetSchedulerSenderId = Guid.Parse("B4541BA9-7B07-4D71-B8E1-6C73D4933EA0");

        public const string TopicTargetStart = "TargetScheduler-TargetStart";
        public const string TopicNewTargetStart = "TargetScheduler-NewTargetStart";
        public const string TopicWaitStart = "TargetScheduler-WaitStart";
        public const string TopicTargetComplete = "TargetScheduler-TargetComplete";
        public const string TopicContainerStopped = "TargetScheduler-ContainerStopped";

        private static readonly string[] Topics = {
            TopicTargetStart, TopicNewTargetStart, TopicWaitStart, TopicTargetComplete, TopicContainerStopped
        };

        private readonly IMessageBroker broker;

        public event EventHandler<TsEvent> EventReceived;

        public TsMessageListener(IMessageBroker broker) {
            this.broker = broker;
            foreach (var topic in Topics) {
                broker.Subscribe(topic, this);
            }
        }

        public Task OnMessageReceived(IMessage message) {
            try {
                var evt = Parse(message);
                if (evt != null) {
                    EventReceived?.Invoke(this, evt);
                }
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: failed to handle message {message?.Topic}: {ex}");
            }
            return Task.CompletedTask;
        }

        internal static TsEvent Parse(IMessage message) {
            if (message == null) { return null; }
            var headers = message.CustomHeaders ?? new Dictionary<string, object>();

            switch (message.Topic) {
                case TopicTargetStart:
                case TopicNewTargetStart: {
                        string target = Header(headers, "TargetName") ?? message.Content?.ToString();
                        if (string.IsNullOrEmpty(target)) { return null; }
                        return new TsEvent {
                            Kind = TsEventKind.TargetStart,
                            Target = new CurrentTarget(
                                Header(headers, "ProjectName"),
                                target,
                                Header(headers, "ExposureFilterName"),
                                ParseDouble(headers, "ExposureLength"),
                                TargetSource.TargetStartMessage),
                            TargetEndTime = message.Expiration?.LocalDateTime,
                            IsNewTarget = message.Topic == TopicNewTargetStart,
                        };
                    }

                case TopicWaitStart: {
                        string target = Header(headers, "TargetName");
                        DateTime? until = message.Content is DateTime dt ? dt : null;
                        return new TsEvent {
                            Kind = TsEventKind.WaitStart,
                            Target = string.IsNullOrEmpty(target) ? null : new CurrentTarget(
                                Header(headers, "ProjectName"), target, null, null, TargetSource.WaitStartMessage),
                            WaitUntil = until,
                        };
                    }

                case TopicTargetComplete:
                    // The panel only needs to know it happened; it keeps showing the target that just finished.
                    return new TsEvent { Kind = TsEventKind.TargetComplete };

                case TopicContainerStopped:
                    return new TsEvent { Kind = TsEventKind.ContainerStopped };

                default:
                    return null;
            }
        }

        private static string Header(IDictionary<string, object> headers, string key) =>
            headers.TryGetValue(key, out var v) && v != null ? v.ToString() : null;

        private static double? ParseDouble(IDictionary<string, object> headers, string key) {
            if (!headers.TryGetValue(key, out var v) || v == null) { return null; }
            if (v is double d) { return d; }
            if (v is IConvertible) {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { }
            }
            return double.TryParse(v.ToString().TrimEnd('s'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : null;
        }

        public void Dispose() {
            foreach (var topic in Topics) {
                try { broker.Unsubscribe(topic, this); } catch { }
            }
        }
    }
}

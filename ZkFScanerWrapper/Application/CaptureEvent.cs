using System.Text.Json.Serialization;


namespace ZkFScanerWrapper.Application
{

        public enum CaptureEventType
        {
            Started,
            PlaceFinger,
            FingerDetected,
            SampleAccepted,
            LiftFinger,
            SampleRejected,
            Merging,
            Uploading,
            Completed,   // terminal
            Failed       // terminal
        }

        [JsonConverter(typeof(UpperSnakeEnumConverter<RejectionReason>))]
        public enum RejectionReason
        {
            LowQuality,
            Mismatch,
            SampleTimeout
        }

        /// <summary>
        /// One progress event streamed to the frontend. Null fields are omitted from the JSON.
        /// SessionId, Sequence and Timestamp are stamped by the CaptureEventLog (Part 5),
        /// so the session only describes WHAT happened.
        /// </summary>
        public sealed record CaptureEvent
        {
            public string SessionId { get; init; } = "";
            public int Sequence { get; init; }
            public DateTimeOffset Timestamp { get; init; }

            public required CaptureEventType Type { get; init; }

            public int? Step { get; init; }
            public int? TotalSteps { get; init; }
            public RejectionReason? Reason { get; init; }
            public int? AttemptsLeft { get; init; }
            public ErrorCode? Code { get; init; }
            public bool? Retryable { get; init; }
            public string? Message { get; init; }   // English, for debugging only

            [JsonIgnore]
            public bool IsTerminal => Type is CaptureEventType.Completed or CaptureEventType.Failed;

            // ---- Factories: the session reads like a story, and shapes can't be built wrong ----

            public static CaptureEvent Started(int totalSteps) =>
                new() { Type = CaptureEventType.Started, TotalSteps = totalSteps };

            public static CaptureEvent PlaceFinger(int step) =>
                new() { Type = CaptureEventType.PlaceFinger, Step = step };

            public static CaptureEvent FingerDetected(int step) =>
                new() { Type = CaptureEventType.FingerDetected, Step = step };

            public static CaptureEvent SampleAccepted(int step) =>
                new() { Type = CaptureEventType.SampleAccepted, Step = step };

            public static CaptureEvent LiftFinger(int step) =>
                new() { Type = CaptureEventType.LiftFinger, Step = step };

            public static CaptureEvent SampleRejected(int step, RejectionReason reason, int attemptsLeft) =>
                new() { Type = CaptureEventType.SampleRejected, Step = step, Reason = reason, AttemptsLeft = attemptsLeft };

            public static CaptureEvent Merging() => new() { Type = CaptureEventType.Merging };

            public static CaptureEvent Uploading() => new() { Type = CaptureEventType.Uploading };

            public static CaptureEvent Completed() => new() { Type = CaptureEventType.Completed };

            public static CaptureEvent Failed(ErrorCode code, string? message = null) =>
                new() { Type = CaptureEventType.Failed, Code = code, Retryable = code.IsRetryable(), Message = message };
        }
    }

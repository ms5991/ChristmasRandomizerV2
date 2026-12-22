using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ChristmasRandomizerV2.Core.Persistence
{
    public sealed class StateSnapshot
    {
        public const int LegacyEmailStatusCutoffYear = 2026;
        public int SchemaVersion { get; set; } = 1;
        public string Revision { get; set; }
        public int EmailStatusBackfilledThroughYear { get; set; }
        public StateConfiguration Configuration { get; set; }
        public List<AnnualAssignment> Assignments { get; set; } = new();
    }

    public sealed class StateConfiguration
    {
        public List<Participant> Names { get; set; } = new();
        public List<ExcludedPair> Restrictions { get; set; } = new();
    }

    public sealed class Participant
    {
        public string Name { get; set; }
        public string Email { get; set; }
    }

    public sealed class ExcludedPair
    {
        public string Person { get; set; }
        public string CannotHave { get; set; }
    }

    public sealed class AssignmentPair
    {
        public string Person { get; set; }
        public string Has { get; set; }
    }

    public sealed class AnnualAssignment
    {
        public int Year { get; set; }
        public Guid RunId { get; set; }
        public List<AssignmentPair> Mapping { get; set; } = new();
        public string NotificationStatus { get; set; } = "not-sent";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? OverriddenByRunId { get; set; }
    }
}

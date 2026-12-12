using System.Text.Json.Serialization;

namespace Overture.Contracts.Rules;

[JsonConverter(typeof(JsonStringEnumConverter<RuleOutcome>))]
public enum RuleOutcome
{
    /// <summary>The rule ran and its edits, if any, were applied.</summary>
    Applied,

    /// <summary>The rule threw, or the worker failed, so the original message was forwarded.</summary>
    Failed,

    /// <summary>The rule did not finish in time, so the original message was forwarded.</summary>
    TimedOut,

    /// <summary>The rule asked for an edit Overture does not allow, so the original message was forwarded.</summary>
    InvalidEdit
}

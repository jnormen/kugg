using Kugg.Features.Actions;

namespace Kugg.Features.Insights;

/// <summary>One committed decision, request for input or owner rework request. Visits are
/// monotonic within a card, including across handoffs. A panel makes one decision.</summary>
public sealed record QualityEvent(int Visit, string Board, string Step, string Kind,
    string? Outcome = null, string? Result = null, bool Rework = false, string? Delivery = null,
    string? Question = null, string? Destination = null);

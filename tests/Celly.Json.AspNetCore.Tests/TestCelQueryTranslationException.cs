namespace Celly.Json.Query;

// Local stub matching Celly.Json.Query.CelQueryTranslationException full type name
// so CelProblemDetailsFilter can be tested without referencing Celly.Json.Query.
internal sealed class CelQueryTranslationException(string message) : InvalidOperationException(message);

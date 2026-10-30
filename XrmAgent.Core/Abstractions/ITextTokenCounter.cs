namespace XrmAgent.Core.Abstractions;

/// <summary>Counts text using the tokenizer verified for the configured provider and model.</summary>
public interface ITextTokenCounter
{
    /// <summary>Returns the token count used for prompt-budget and persistence calculations.</summary>
    int CountTokens(string text);
}

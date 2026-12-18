namespace Anwebte.Core.Auth;

/// <summary>An auth step failed (token endpoint refused, key unreadable); shown as the request's error.</summary>
public sealed class AuthException(string message, Exception? inner = null) : Exception(message, inner);

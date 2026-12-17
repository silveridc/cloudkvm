namespace Control.Services;

public sealed record VncTicketCreation(string Token, string Password, DateTimeOffset ExpiresAt);

namespace Backend.Models;

public record ManuscriptDeal(int Id, string Title, string Author, string Publisher, string Stage, int AdvanceAmount, DateTime CreatedAt);

public record CreateDealRequest(string Title, string Author, string? Publisher, int AdvanceAmount);

public record MoveDealRequest(string Stage);

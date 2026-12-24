using Backend.Helpers;
using Backend.Models;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DealsController : ControllerBase
{
    private const string Columns = "id, title, author, publisher, stage, advance_amount, created_at";
    private static readonly string[] Stages = { "Submitted", "Reading", "Offer", "Contract negotiation", "Signed" };
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);
    private static bool _schemaReady;

    private readonly string _connectionString;

    public DealsController(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Database connection string not found");
    }

    // GET: api/deals
    [HttpGet]
    public Task<IActionResult> GetDeals() => WithDatabase(async conn =>
    {
        var deals = new List<ManuscriptDeal>();
        await using var cmd = new NpgsqlCommand($"SELECT {Columns} FROM public.manuscript_deals ORDER BY id", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            deals.Add(ReadDeal(reader));
        return Ok(deals);
    });

    // POST: api/deals
    [HttpPost]
    public Task<IActionResult> CreateDeal([FromBody] CreateDealRequest request) => WithDatabase(async conn =>
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Author))
            return BadRequest(new { error = "Title and author are required." });
        if (request.AdvanceAmount < 0)
            return BadRequest(new { error = "The advance cannot be negative." });

        await using var cmd = new NpgsqlCommand($@"
            INSERT INTO public.manuscript_deals (title, author, publisher, stage, advance_amount)
            VALUES (@title, @author, @publisher, @stage, @advance)
            RETURNING {Columns}", conn);
        cmd.Parameters.AddWithValue("title", request.Title.Trim());
        cmd.Parameters.AddWithValue("author", request.Author.Trim());
        cmd.Parameters.AddWithValue("publisher", request.Publisher?.Trim() ?? "");
        cmd.Parameters.AddWithValue("stage", Stages[0]);
        cmd.Parameters.AddWithValue("advance", request.AdvanceAmount);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return Ok(ReadDeal(reader));
    });

    // PUT: api/deals/5/stage
    [HttpPut("{id:int}/stage")]
    public Task<IActionResult> MoveDeal(int id, [FromBody] MoveDealRequest request) => WithDatabase(async conn =>
    {
        if (!Stages.Contains(request.Stage))
            return BadRequest(new { error = "Unknown stage." });

        await using var cmd = new NpgsqlCommand($@"
            UPDATE public.manuscript_deals SET stage = @stage, updated_at = NOW()
            WHERE id = @id
            RETURNING {Columns}", conn);
        cmd.Parameters.AddWithValue("stage", request.Stage);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return NotFound(new { error = "Deal not found." });
        return Ok(ReadDeal(reader));
    });

    // Opens the database, makes sure the table exists, then runs the action.
    // Over the monthly limit, the visitor gets the "resting" answer instead of an error.
    private async Task<IActionResult> WithDatabase(Func<NpgsqlConnection, Task<IActionResult>> action)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureSchemaAsync(conn);
            return await action(conn);
        }
        catch (Exception ex) when (DatabaseQuota.IsExceeded(ex))
        {
            return StatusCode(503, new { code = "database_resting", error = "This app is resting and will be back soon." });
        }
    }

    private static async Task EnsureSchemaAsync(NpgsqlConnection conn)
    {
        if (_schemaReady) return;

        await SchemaLock.WaitAsync();
        try
        {
            if (_schemaReady) return;

            await using (var existsCmd = new NpgsqlCommand("SELECT to_regclass('public.manuscript_deals') IS NULL", conn))
            {
                var isNew = (bool)(await existsCmd.ExecuteScalarAsync())!;

                await using var createCmd = new NpgsqlCommand(@"
                    CREATE TABLE IF NOT EXISTS public.manuscript_deals (
                        id SERIAL PRIMARY KEY,
                        title TEXT NOT NULL,
                        author TEXT NOT NULL,
                        publisher TEXT NOT NULL DEFAULT '',
                        stage TEXT NOT NULL,
                        advance_amount INTEGER NOT NULL DEFAULT 0,
                        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                    )", conn);
                await createCmd.ExecuteNonQueryAsync();

                // Sample deals, only when the table is brand new
                if (isNew)
                {
                    var samples = new (string Title, string Author, string Publisher, string Stage, int Advance)[]
                    {
                        ("Salt and Static", "Dev Rao", "Northgate Books", "Submitted", 0),
                        ("The Lighthouse Keeper's Daughter", "Maya Ortiz", "Harbor & Pine", "Reading", 45000),
                        ("Orchard Winter", "Ines Calder", "Lantern House", "Offer", 60000),
                        ("The Quiet Map", "Tomas Berg", "Riverside Press", "Contract negotiation", 80000),
                        ("Glass Hours", "Ada Lind", "Harbor & Pine", "Signed", 35000),
                    };
                    foreach (var s in samples)
                    {
                        await using var seedCmd = new NpgsqlCommand(@"
                            INSERT INTO public.manuscript_deals (title, author, publisher, stage, advance_amount)
                            VALUES (@title, @author, @publisher, @stage, @advance)", conn);
                        seedCmd.Parameters.AddWithValue("title", s.Title);
                        seedCmd.Parameters.AddWithValue("author", s.Author);
                        seedCmd.Parameters.AddWithValue("publisher", s.Publisher);
                        seedCmd.Parameters.AddWithValue("stage", s.Stage);
                        seedCmd.Parameters.AddWithValue("advance", s.Advance);
                        await seedCmd.ExecuteNonQueryAsync();
                    }
                }
            }

            _schemaReady = true;
        }
        finally
        {
            SchemaLock.Release();
        }
    }

    private static ManuscriptDeal ReadDeal(NpgsqlDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetInt32(5),
        reader.GetDateTime(6));
}

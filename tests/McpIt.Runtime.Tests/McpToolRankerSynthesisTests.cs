using McpIt;

namespace McpIt.Runtime.Tests;

// A tool without a description is ranked on text synthesized from its HTTP verb, route and
// parameter names (#21). The synthesized text is used for ranking only; the descriptor and the
// search_tools output keep the description null.
public class McpToolRankerSynthesisTests
{
    private static readonly McpToolDescriptor[] Catalog =
    [
        // No <summary>: before #21 only weak route/parameter evidence matched.
        new("searchReservations") { HttpMethod = "GET", Route = "/api/reservations/search", Parameters = ["reservationNumber", "guestName"], ReadOnly = true },
        new("deleteReservation") { HttpMethod = "DELETE", Route = "/api/reservations/{reservationNumber}", Parameters = ["reservationNumber"], Destructive = true },
        new("listRooms") { Title = "List Rooms", Description = "Lists rooms, with their number and floor.", HttpMethod = "GET", Route = "/api/rooms", Parameters = ["floor"], ReadOnly = true },
        new("getInvoice") { Title = "Get Invoice", Description = "Gets an invoice.", HttpMethod = "GET", Route = "/api/invoices/{id}", Parameters = ["id"], ReadOnly = true },
    ];

    [Fact]
    public void Description_less_tool_is_found_by_its_parameter_words_and_verb()
    {
        var results = McpToolRanker.Rank(Catalog, "find a booking by its number", top: 3);

        Assert.Equal("searchReservations", results[0].Tool.Name);
    }

    [Fact]
    public void Verb_words_help_a_description_less_tool()
    {
        // "remove" is not in deleteReservation's name, route or parameters; the DELETE verb
        // contributes it to the synthesized ranking text.
        var results = McpToolRanker.Rank(Catalog, "remove it", top: 2);

        Assert.Equal("deleteReservation", results[0].Tool.Name);
    }

    [Fact]
    public void A_declared_description_is_not_augmented()
    {
        // listRooms has a description, so "find" (a synthesized GET word) does not match it.
        var results = McpToolRanker.Rank(Catalog, "find", top: 4);

        Assert.DoesNotContain(results, m => m.Tool.Name is "listRooms" or "getInvoice");
    }

    [Fact]
    public void Synthesized_text_is_not_shown_to_clients()
    {
        var json = new McpToolSearchTool(new McpToolIndex(Catalog), new McpToolSearchOptions())
            .Search("reservation number");

        Assert.Contains("\"name\":\"searchReservations\"", json);
        Assert.Contains("\"description\":null", json);
    }
}

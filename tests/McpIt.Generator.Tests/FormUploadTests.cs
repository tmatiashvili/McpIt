using System.Text.Json;
using McpIt;

namespace McpIt.Generator.Tests;

/// <summary>
/// File uploads (IFormFile, IFormFileCollection, IFormFile[] / List&lt;IFormFile&gt;) and
/// [FromForm] arguments (#23): the schema asks for McpFileArgument objects instead of describing
/// IFormFile, and the tool sends a McpFormBody (multipart/form-data) with the part names model
/// binding reads.
/// </summary>
public class FormUploadTests
{
    private static string Controller(string action, string types = "") => $$"""
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.ComponentModel;
        using System.ComponentModel.DataAnnotations;
        using McpIt;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;
        namespace Demo;
        {{types}}
        [ApiController]
        public class DocsController : ControllerBase
        {
            {{action}}
        }
        """;

    private const string Tool = "Demo.Generated.DocsController_Upload_Tool";

    private static McpFileArgument File(string name, string base64 = "aGk=", string? contentType = null) =>
        new() { FileName = name, ContentBase64 = base64, ContentType = contentType };

    private static McpFormBody Form(RecordedCall call)
    {
        Assert.Equal(typeof(McpFormBody), call.BodyType);
        return Assert.IsType<McpFormBody>(call.Body);
    }

    private static string[] PropertyNames(JsonElement schema) =>
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();

    private static void AssertFileSchema(JsonElement file)
    {
        // (#30) contentBase64 and resourceUri are both optional in the schema; exactly one of them is
        // checked at call time, and the descriptions say so.
        Assert.Equal(["fileName", "contentType", "contentBase64", "resourceUri"], PropertyNames(file));
        var required = file.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(["fileName"], required);
        var properties = file.GetProperty("properties");
        Assert.Contains("resourceUri", properties.GetProperty("contentBase64").GetProperty("description").GetString());
        Assert.Contains("instead of contentBase64", properties.GetProperty("resourceUri").GetProperty("description").GetString());
    }

    [Fact]
    public void IFormFile_argument_is_a_file_object_sent_as_a_file_part()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Uploads a document.</summary>
            [HttpPost("api/docs/{folder}")]
            [McpTool(AllowDestructive = true)]
            public IActionResult Upload(string folder, IFormFile file) => Ok();
            """));

        Assert.Contains("param file -> ParameterSource.Form", runner.Result.AllGeneratedSource);
        Assert.Empty(runner.Result.Diagnostics.Where(d => d.Id == "MCPGEN007"));

        var schema = runner.Schema(Tool);
        AssertFileSchema(schema.GetProperty("properties").GetProperty("file"));
        Assert.DoesNotContain("contentDisposition", schema.GetRawText());
        Assert.DoesNotContain("headers", schema.GetRawText());
        Assert.Contains("file", runner.Required(Tool));

        var arg = File("a.pdf", contentType: "application/pdf");
        var call = runner.Call(Tool, new() { ["folder"] = "inbox", ["file"] = arg });
        Assert.Equal("POST", call.Method);
        Assert.Equal("api/docs/inbox", call.Path);
        Assert.Null(call.Query);
        var form = Form(call);
        Assert.Empty(form.Fields);
        var part = Assert.Single(form.Files);
        Assert.Equal("file", part.Key);
        Assert.Same(arg, part.Value);
    }

    [Fact]
    public void Nullable_IFormFile_is_optional()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Uploads a document.</summary>
            [HttpPost("api/docs")]
            [McpTool]
            public IActionResult Upload(IFormFile? file) => Ok();
            """));

        Assert.Empty(runner.Required(Tool));
        var form = Form(runner.Call(Tool));
        Assert.Empty(form.Files);
    }

    [Theory]
    [InlineData("IFormFileCollection files")]
    [InlineData("IFormFile[] files")]
    [InlineData("List<IFormFile> files")]
    [InlineData("IEnumerable<IFormFile> files")]
    [InlineData("IReadOnlyList<IFormFile> files")]
    public void File_collections_are_arrays_of_file_objects_sent_as_repeated_parts(string parameter)
    {
        var runner = GeneratedToolRunner.Compile(Controller($$"""
            /// <summary>Uploads documents.</summary>
            [HttpPost("api/docs")]
            [McpTool]
            public IActionResult Upload({{parameter}}) => Ok();
            """));

        var files = runner.Schema(Tool).GetProperty("properties").GetProperty("files");
        Assert.Equal("array", files.GetProperty("type").ValueKind == JsonValueKind.Array
            ? files.GetProperty("type")[0].GetString()
            : files.GetProperty("type").GetString());
        AssertFileSchema(files.GetProperty("items"));

        var form = Form(runner.Call(Tool, new() { ["files"] = new[] { File("a.txt"), File("b.txt") } }));
        Assert.Equal(["files", "files"], form.Files.Select(f => f.Key).ToArray());
        Assert.Equal(["a.txt", "b.txt"], form.Files.Select(f => f.Value.FileName).ToArray());
    }

    [Fact]
    public void FromForm_name_renames_the_part_and_simple_form_fields_are_text_parts()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Uploads a document.</summary>
            [HttpPost("api/docs")]
            [McpTool]
            public IActionResult Upload(
                [FromForm(Name = "doc")] IFormFile file,
                [FromForm] string title,
                [FromForm(Name = "tag")] string[]? tags,
                [FromForm] DateTimeOffset? takenAt,
                [FromForm] int pages = 1) => Ok();
            """));

        Assert.Equal(["file", "title"], runner.Required(Tool).OrderBy(x => x).ToArray());
        var form = Form(runner.Call(Tool, new()
        {
            ["file"] = File("a.pdf"), ["title"] = "Q1 report", ["tags"] = new[] { "x", "y" },
            ["takenAt"] = (DateTimeOffset?)new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero),
        }));

        Assert.Equal("doc", Assert.Single(form.Files).Key);
        Assert.Equal(
            ["title=Q1 report", "tag=x", "tag=y", "takenAt=2027-01-02T03:04:05.0000000+00:00", "pages=1"],
            form.Fields.Select(f => f.Key + "=" + f.Value).ToArray());
    }

    private const string UploadRequest = """
        public class UploadRequest
        {
            /// <summary>The order the document belongs to.</summary>
            public Guid OrderId { get; set; }
            [Description("Document title.")]
            public string? Title { get; set; }
            public IFormFile? File { get; set; }
        }
        """;

    [Fact]
    public void Issue_repro_FromForm_model_with_a_file_becomes_a_mirror_object()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Attaches a document to an order.</summary>
            [HttpPost("api/orders/documents")]
            [McpTool(AllowDestructive = true)]
            public System.Threading.Tasks.Task<IActionResult> Upload([FromForm] UploadRequest request)
                => System.Threading.Tasks.Task.FromResult<IActionResult>(Ok());
            """, UploadRequest));

        var request = runner.Schema(Tool).GetProperty("properties").GetProperty("request");
        Assert.Equal(["orderId", "title", "file"], PropertyNames(request));
        AssertFileSchema(request.GetProperty("properties").GetProperty("file"));
        Assert.Equal("The order the document belongs to.",
            request.GetProperty("properties").GetProperty("orderId").GetProperty("description").GetString());
        Assert.Equal("Document title.",
            request.GetProperty("properties").GetProperty("title").GetProperty("description").GetString());
        Assert.Empty(runner.Required(Tool));

        var orderId = Guid.Parse("3f25e3c4-0c1b-4d6e-9a51-7f1e2d3c3301");
        var file = File("invoice.pdf", contentType: "application/pdf");
        var model = runner.Create(Tool + "+RequestForm", new() { ["OrderId"] = (Guid?)orderId, ["Title"] = "Invoice", ["File"] = file });
        var form = Form(runner.Call(Tool, new() { ["request"] = model }));
        Assert.Equal(["OrderId=" + orderId, "Title=Invoice"], form.Fields.Select(f => f.Key + "=" + f.Value).ToArray());
        var part = Assert.Single(form.Files);
        Assert.Equal("File", part.Key);
        Assert.Same(file, part.Value);

        // Members the agent leaves out are not sent, so the model keeps its defaults.
        var partial = runner.Create(Tool + "+RequestForm", new() { ["Title"] = "Only a title" });
        var partialForm = Form(runner.Call(Tool, new() { ["request"] = partial }));
        Assert.Equal(["Title=Only a title"], partialForm.Fields.Select(f => f.Key + "=" + f.Value).ToArray());
        Assert.Empty(partialForm.Files);

        // The whole object may be left out, as MVC creates it anyway.
        var empty = Form(runner.Call(Tool));
        Assert.Empty(empty.Fields);
    }

    [Fact]
    public void FromForm_model_member_names_prefixes_nesting_and_required_members()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Uploads a claim.</summary>
            [HttpPost("api/claims")]
            [McpTool]
            public IActionResult Upload([FromForm(Name = "claim")] ClaimForm form) => Ok();
            """, """
            public class Address { public string? City { get; set; } public int Zip { get; set; } }
            public class ClaimForm
            {
                [Required] public string Reference { get; set; } = "";
                public int? Amount { get; set; }
                public List<int>? Codes { get; set; }
                [BindProperty(Name = "photo")] public IFormFile Photo { get; set; } = null!;
                public List<IFormFile>? Attachments { get; set; }
                public Address? Address { get; set; }
                [BindNever] public string? Internal { get; set; }
                [FromQuery] public string? FromQueryString { get; set; }
                public string Computed => "x";
            }
            """));

        var schema = runner.Schema(Tool).GetProperty("properties").GetProperty("form");
        Assert.Equal(["reference", "amount", "codes", "photo", "attachments", "address"], PropertyNames(schema));
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).OrderBy(x => x).ToArray();
        Assert.Equal(["photo", "reference"], required);

        var address = runner.Create("Demo.Address", new() { ["City"] = "Tbilisi", ["Zip"] = 1000 });
        var model = runner.Create(Tool + "+FormForm", new()
        {
            ["Reference"] = "R-1", ["Amount"] = (int?)42, ["Codes"] = new List<int> { 1, 2 },
            ["Photo"] = File("p.jpg", contentType: "image/jpeg"),
            ["Attachments"] = new[] { File("a.txt"), File("b.txt") }, ["Address"] = address,
        });
        var form = Form(runner.Call(Tool, new() { ["form"] = model }));
        Assert.Equal(
            ["claim.Reference=R-1", "claim.Amount=42", "claim.Codes=1", "claim.Codes=2",
             "claim.Address.City=Tbilisi", "claim.Address.Zip=1000"],
            form.Fields.Select(f => f.Key + "=" + f.Value).ToArray());
        Assert.Equal(["claim.photo", "claim.Attachments", "claim.Attachments"], form.Files.Select(f => f.Key).ToArray());
    }

    // ------------------------------------------------------------------ #30 nested files, collections

    private static string[] Fields(McpFormBody form) => form.Fields.Select(f => f.Key + "=" + f.Value).ToArray();

    [Fact]
    public void File_in_a_nested_object_gets_a_nested_mirror_class_and_a_dotted_part_name()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Files a claim.</summary>
            [HttpPost("api/claims")]
            [McpTool(AllowDestructive = true)]
            public IActionResult Upload([FromForm] ClaimRequest request) => Ok();
            """, """
            public class Geo { public double Lat { get; set; } }
            public class Scan { public IFormFile? Page { get; set; } }
            public class Attachment
            {
                /// <summary>What the file shows.</summary>
                public string? Caption { get; set; }
                public IFormFile? File { get; set; }
                public List<IFormFile>? Extra { get; set; }
                public Geo? Geo { get; set; }
                public Scan? Scan { get; set; }
            }
            public class ClaimRequest
            {
                public string? Title { get; set; }
                public Attachment? Attachment { get; set; }
            }
            """));

        var request = runner.Schema(Tool).GetProperty("properties").GetProperty("request");
        Assert.Equal(["title", "attachment"], PropertyNames(request));
        var attachment = request.GetProperty("properties").GetProperty("attachment");
        Assert.Equal(["caption", "file", "extra", "geo", "scan"], PropertyNames(attachment));
        Assert.Equal("What the file shows.",
            attachment.GetProperty("properties").GetProperty("caption").GetProperty("description").GetString());
        AssertFileSchema(attachment.GetProperty("properties").GetProperty("file"));
        AssertFileSchema(attachment.GetProperty("properties").GetProperty("scan").GetProperty("properties").GetProperty("page"));
        Assert.DoesNotContain("contentDisposition", runner.Schema(Tool).GetRawText());

        var file = File("photo.jpg", contentType: "image/jpeg");
        var page = File("page1.png");
        var model = runner.Create(Tool + "+RequestForm", new()
        {
            ["Title"] = "Dent",
            ["Attachment"] = runner.Create(Tool + "+RequestFormAttachment", new()
            {
                ["Caption"] = "front", ["File"] = file, ["Extra"] = new[] { File("x.txt"), File("y.txt") },
                ["Geo"] = runner.Create("Demo.Geo", new() { ["Lat"] = 41.7 }),
                ["Scan"] = runner.Create(Tool + "+RequestFormAttachmentScan", new() { ["Page"] = page }),
            }),
        });
        var form = Form(runner.Call(Tool, new() { ["request"] = model }));
        Assert.Equal(["Title=Dent", "Attachment.Caption=front", "Attachment.Geo.Lat=41.7"], Fields(form));
        Assert.Equal(["Attachment.File", "Attachment.Extra", "Attachment.Extra", "Attachment.Scan.Page"],
            form.Files.Select(f => f.Key).ToArray());
        Assert.Same(file, form.Files[0].Value);
        Assert.Same(page, form.Files[3].Value);

        // A missing nested object sends nothing for it.
        var bare = runner.Create(Tool + "+RequestForm", new() { ["Title"] = "Only" });
        var bareForm = Form(runner.Call(Tool, new() { ["request"] = bare }));
        Assert.Equal(["Title=Only"], Fields(bareForm));
        Assert.Empty(bareForm.Files);
    }

    [Theory]
    [InlineData("List<Line>?", true)]
    [InlineData("Line[]?", false)]
    public void Collection_of_objects_without_files_keeps_its_type_and_sends_indexed_names(string type, bool list)
    {
        var runner = GeneratedToolRunner.Compile(Controller($$"""
            /// <summary>Places an order.</summary>
            [HttpPost("api/orders")]
            [McpTool(AllowDestructive = true)]
            public IActionResult Upload([FromForm(Name = "order")] OrderRequest request) => Ok();
            """, $$"""
            public class Line
            {
                public string? Sku { get; set; }
                public int Qty { get; set; }
                public int[]? Codes { get; set; }
            }
            public class OrderRequest
            {
                public string? Note { get; set; }
                public {{type}} Lines { get; set; }
            }
            """));

        var lines = runner.Schema(Tool).GetProperty("properties").GetProperty("request")
            .GetProperty("properties").GetProperty("lines");
        Assert.Contains("array", lines.GetProperty("type").GetRawText());
        Assert.Equal(["sku", "qty", "codes"], PropertyNames(lines.GetProperty("items")));
        Assert.DoesNotContain("RequestFormLinesItem", runner.Result.AllGeneratedSource);

        var items = runner.Collection("Demo.Line", list,
            runner.Create("Demo.Line", new() { ["Sku"] = "A-1", ["Qty"] = 2, ["Codes"] = new[] { 7, 8 } }),
            runner.Create("Demo.Line", new() { ["Sku"] = "B-2", ["Qty"] = 1 }));
        var model = runner.Create(Tool + "+RequestForm", new() { ["Note"] = "n", ["Lines"] = items });
        var form = Form(runner.Call(Tool, new() { ["request"] = model }));
        Assert.Equal(
            ["order.Note=n", "order.Lines[0].Sku=A-1", "order.Lines[0].Qty=2", "order.Lines[0].Codes=7",
             "order.Lines[0].Codes=8", "order.Lines[1].Sku=B-2", "order.Lines[1].Qty=1"],
            Fields(form));
        Assert.Empty(form.Files);
    }

    [Fact]
    public void Collection_of_objects_with_files_becomes_an_array_of_item_mirrors()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Uploads a batch.</summary>
            [HttpPost("api/batches")]
            [McpTool(AllowDestructive = true)]
            public IActionResult Upload([FromForm] BatchRequest request) => Ok();
            """, """
            public class Tag { public string? Name { get; set; } }
            public class Item
            {
                [Required] public string Name { get; set; } = "";
                public IFormFile? File { get; set; }
                public List<Tag>? Tags { get; set; }
            }
            public class BatchRequest
            {
                public int Batch { get; set; }
                public List<Item> Items { get; set; } = new();
            }
            """));

        var request = runner.Schema(Tool).GetProperty("properties").GetProperty("request");
        Assert.Equal(["items"], request.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var items = request.GetProperty("properties").GetProperty("items");
        Assert.Contains("array", items.GetProperty("type").GetRawText());
        var item = items.GetProperty("items");
        Assert.Equal(["name", "file", "tags"], PropertyNames(item));
        Assert.Equal(["name"], item.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        AssertFileSchema(item.GetProperty("properties").GetProperty("file"));

        var a = File("a.pdf");
        var c = File("c.pdf");
        var model = runner.Create(Tool + "+RequestForm", new()
        {
            ["Batch"] = (int?)3,
            ["Items"] = runner.Collection(Tool + "+RequestFormItemsItem", list: false,
                runner.Create(Tool + "+RequestFormItemsItem", new()
                {
                    ["Name"] = "first", ["File"] = a,
                    ["Tags"] = runner.Collection("Demo.Tag", list: true,
                        runner.Create("Demo.Tag", new() { ["Name"] = "x" }), runner.Create("Demo.Tag", new() { ["Name"] = "y" })),
                }),
                runner.Create(Tool + "+RequestFormItemsItem", new() { ["Name"] = "second" }),
                runner.Create(Tool + "+RequestFormItemsItem", new() { ["Name"] = "third", ["File"] = c })),
        });
        var form = Form(runner.Call(Tool, new() { ["request"] = model }));
        Assert.Equal(
            ["Batch=3", "Items[0].Name=first", "Items[0].Tags[0].Name=x", "Items[0].Tags[1].Name=y",
             "Items[1].Name=second", "Items[2].Name=third"],
            Fields(form));
        Assert.Equal(["Items[0].File", "Items[2].File"], form.Files.Select(f => f.Key).ToArray());
        Assert.Same(a, form.Files[0].Value);
        Assert.Same(c, form.Files[1].Value);
    }

    [Fact]
    public void Nesting_stops_at_three_levels()
    {
        var runner = GeneratedToolRunner.Compile(Controller("""
            /// <summary>Uploads.</summary>
            [HttpPost("api/deep")]
            [McpTool(AllowDestructive = true)]
            public IActionResult Upload([FromForm] Level0 request) => Ok();
            """, """
            public class Level3 { public IFormFile? File { get; set; } public string? Name { get; set; } }
            public class Level2 { public IFormFile? File { get; set; } public Level3? Next { get; set; } public List<Level3>? Many { get; set; } }
            public class Level1 { public Level2? Next { get; set; } }
            public class Level0 { public Level1? Next { get; set; } }
            """));

        var source = runner.Result.AllGeneratedSource;
        Assert.Contains("AddFile(\"Next.Next.File\"", source);
        Assert.DoesNotContain("Next.Next.Next", source);
        Assert.DoesNotContain("Many", source);
        var schema = runner.Schema(Tool).GetRawText();
        Assert.DoesNotContain("contentDisposition", schema);
    }

    [Fact]
    public void Minimal_api_handler_with_a_file_sends_a_form()
    {
        var runner = GeneratedToolRunner.Compile("""
            #nullable enable
            using McpIt;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            namespace Demo
            {
                public static class DocHandlers
                {
                    /// <summary>Uploads a document.</summary>
                    [McpTool(Name = "uploadDoc")]
                    public static string Upload(IFormFile file, string? note) => file.FileName;
                }
                public class AppHost : IEndpointRouteBuilder
                {
                    public void Register(IEndpointRouteBuilder app) => app.MapPost("/docs", DocHandlers.Upload);
                }
            }
            """ + MinimalApiGeneratorTests.Stub);

        var source = runner.Result.AllGeneratedSource;
        Assert.Contains("param file -> ParameterSource.Form", source);
        Assert.Contains("global::McpIt.McpFileArgument file", source);

        var tool = source.Split("public static class ")[1].Split('\n')[0].Trim();
        var call = runner.Call("Demo.Generated." + tool, new() { ["file"] = File("a.txt"), ["note"] = "n" });
        Assert.Equal("docs", call.Path.TrimStart('/'));
        Assert.Equal("note=n", call.Query);
        Assert.Equal("file", Assert.Single(Form(call).Files).Key);
    }

    [Fact]
    public void McpToolBody_next_to_a_form_argument_is_reported_and_ignored()
    {
        var result = GeneratorTestHarness.Run(Controller("""
            /// <summary>Uploads a document.</summary>
            [HttpPost("api/docs")]
            [McpTool]
            [McpToolBody(typeof(string))]
            public IActionResult Upload(IFormFile file) => Ok();
            """));

        Assert.Single(result.Diagnostics, d => d.Id == "MCPGEN006");
        Assert.DoesNotContain("param body", result.AllGeneratedSource);
    }
}

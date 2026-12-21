# McpItApi

Run `dotnet run` from this directory. The local launch profile starts the API at
`http://localhost:5000` in Development.

1. Open [the sample order](http://localhost:5000/orders/7) to see `order-7`.
2. Open [the playground](http://localhost:5000/mcp/playground) and connect.
3. Select `getOrder`, supply `{"id":7}`, and run it. You should see the same result.

To use another MCP client, connect it to `http://localhost:5000/mcp` over Streamable HTTP.
If you change the port, update the URLs above to match the address printed at startup.

To add a tool, map another handler in `Program.cs`, annotate the method with
`[McpTool]`, and describe its purpose in an XML summary. Rebuild to generate the tool.

The playground is available only in Development. The example API and MCP endpoint
allow anonymous access. Configure authentication and authorization on both before
exposing private data or operations.

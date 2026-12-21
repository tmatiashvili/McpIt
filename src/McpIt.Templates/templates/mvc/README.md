# McpItMvcApi

Run locally with the development playground enabled.

```sh
dotnet run
```

Open [the playground](http://localhost:5000/mcp/playground), select **getOrder** and supply `{"id":42}`. Compare the result with [the REST response](http://localhost:5000/api/orders/42). Both paths call the same action in `Controllers/OrdersController.cs`.

Connect a Streamable HTTP client to `http://localhost:5000/mcp`. This example uses public sample data. Configure authentication and authorization before exposing private data.

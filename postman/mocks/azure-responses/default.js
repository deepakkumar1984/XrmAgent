// Deliberately small stand-in, not a claim about live Azure behavior.
const http = require("http");
http.createServer((req, res) => {
  if (req.method !== "POST" || req.url !== "/openai/v1/responses") {
    res.writeHead(501); return res.end();
  }
  const body = req.body;
  if (!body || body.model !== "gpt-6.1-terra" || body.store !== false ||
      body.max_output_tokens !== 100 || !Array.isArray(body.input) ||
      !Array.isArray(body.tools) || req.headers["api-key"] !== "simulation-key") {
    res.writeHead(400, { "Content-Type": "application/json" });
    return res.end(JSON.stringify({ error: { message: "Unexpected test request" } }));
  }
  const text = body.input[body.input.length - 1].content;
  if (text === "simulate-rate-limit") {
    res.writeHead(429, { "Content-Type": "application/json" });
    return res.end(JSON.stringify({ error: { message: "simulated" } }));
  }
  if (text === "simulate-redirect") {
    res.writeHead(302, { Location: "/openai/v1/responses" });
    return res.end();
  }
  const respond = () => {
    if (body.stream) {
      res.writeHead(200, { "Content-Type": "text/event-stream" });
      return res.end('event: response.output_text.delta\ndata: {"type":"response.output_text.delta","delta":"hello"}\n\nevent: response.completed\ndata: {"type":"response.completed","response":{"status":"completed"}}\n\n');
    }
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ id: "resp_simulated", object: "response", status: "completed",
      output: [{ type: "message", role: "assistant", content: [{ type: "output_text", text: "hello", annotations: [] }] }] }));
  };
  if (text === "simulate-delay") return setTimeout(respond, 2000);
  respond();
}).listen(process.env.PORT || 4500);

// Scripted agents for a LOCAL demo: they call the site's real MCP tools (the same ones Hermes uses on live), so the
// board, the arm and the timeline move exactly as with the real agents. Keys come from the environment
// (Mcp__Clients__agent_*__Key, set when the local site starts); never a live key.
const BASE = (process.env.BASE_URL || 'http://localhost:5180').replace(/\/$/, '');
const key = scope => process.env[`Mcp__Clients__${scope.replace(/-/g, '_')}__Key`];
const sessions = {};
async function rpc(scope, body, session) {
  const r = await fetch(BASE + '/mcp', { method: 'POST', headers: { 'Content-Type': 'application/json',
    Accept: 'application/json, text/event-stream', Authorization: 'Bearer ' + key(scope), ...(session ? { 'Mcp-Session-Id': session } : {}) },
    body: JSON.stringify(body) });
  if (r.status >= 400) throw new Error(`${scope}: HTTP ${r.status}`);
  const text = await r.text(), data = text.split('\n').filter(l => l.startsWith('data:')).map(l => l.slice(5)).pop() ?? text;
  return { session: r.headers.get('mcp-session-id'), json: data ? JSON.parse(data) : null };
}
async function call(scope, tool, args) {
  if (!sessions[scope]) {
    const init = await rpc(scope, { jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18',
      capabilities: {}, clientInfo: { name: 'local-demo', version: '1' } } });
    sessions[scope] = init.session;
    await rpc(scope, { jsonrpc: '2.0', method: 'notifications/initialized' }, init.session).catch(() => {});
  }
  const { json } = await rpc(scope, { jsonrpc: '2.0', id: Date.now(), method: 'tools/call', params: { name: tool, arguments: args } }, sessions[scope]);
  const out = json?.result?.content?.map(c => c.text).join('\n') ?? JSON.stringify(json?.error);
  console.log(`[${scope}] ${tool} → ${out.split('\n')[0].slice(0, 140)}`);
  return out;
}
async function checkIn(scopes) {   // what hermes/inbox.sh does every minute: the Office shows them as checking in
  for (const s of scopes) await fetch(BASE + '/api/agents/inbox', { headers: { Authorization: 'Bearer ' + key(s) } }).catch(() => {});
}
const ALL = ['agent-orchestrator', 'agent-support', 'agent-finance', 'agent-content', 'agent-marketing', 'agent-it'];
module.exports = { call, checkIn, ALL };
if (require.main === module) (async () => { await checkIn(ALL); console.log(await call('agent-orchestrator', 'my_work', {})); })();

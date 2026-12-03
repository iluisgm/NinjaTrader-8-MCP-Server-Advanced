import { writeFileSync } from "node:fs";
import { join } from "node:path";

/** A scripted Node executable; it never loads a real provider, auth store or user configuration. */
export function fakeClaude(directory: string, options: { auth?: unknown; result?: unknown; mode?: "invalid" | "error" | "wait" | "oversize" | "envelope-error" | "truncated" | "slow-rounds"; capture?: string; trace?: string; captureAll?: string; results?: unknown[]; delayMs?: number } = {}) {
  const path = join(directory, "fake-claude.mjs");
  const auth = options.auth ?? { loggedIn: true, authMethod: "claude.ai", apiProvider: "firstParty" };
  const result = options.result ?? { structured_output: { text: "fake reply", toolCalls: [] }, usage: { input_tokens: 100, output_tokens: 20 }, total_cost_usd: 0.001 };
  writeFileSync(path, `import {writeFileSync,appendFileSync,readFileSync} from 'node:fs';
const args=process.argv.slice(2);
${options.trace ? `appendFileSync(${JSON.stringify(options.trace)},JSON.stringify(args)+'\\n');` : ""}
if(args.includes('--help')){process.stdout.write('--safe-mode --restricted --tools --strict-mcp-config --no-session-persistence --permission-prompts --json-schema --max-budget-usd --input-format');process.exit(0);}
if(args.includes('auth')){process.stdout.write(${JSON.stringify(JSON.stringify(auth))});process.exit(0);}
// The real CLI (2.1.x) validates --json-schema before reading stdin and cannot resolve the 2020-12 meta-schema URI that zod writes.
const si=args.indexOf('--json-schema');if(si>=0){let sc;try{sc=JSON.parse(args[si+1]);}catch{process.stderr.write('Error: --json-schema is not valid JSON');process.exit(1);}if(sc&&sc.$schema&&sc.$schema!=='http://json-schema.org/draft-07/schema#'){process.stderr.write('Error: --json-schema is not a valid JSON Schema: no schema with key or ref "'+sc.$schema+'"');process.exit(1);}}
let input='';for await(const chunk of process.stdin)input+=chunk;
const ii=args.indexOf('--input-format');const streamIn=ii>=0&&args[ii+1]==='stream-json';
// stream-json input is one user message and needs stream-json output with --verbose, like the real CLI.
if(streamIn){let m;try{m=JSON.parse(input.trim());}catch{process.stderr.write('Error: bad stream-json input');process.exit(1);}if(m.type!=='user'||!Array.isArray(m.message?.content)||args[args.indexOf('--output-format')+1]!=='stream-json'||!args.includes('--verbose')){process.stderr.write('Error: stream-json needs --output-format stream-json --verbose');process.exit(1);}}
${options.capture ? `writeFileSync(${JSON.stringify(options.capture)},JSON.stringify({args,input,env:process.env}));` : ""}
${options.captureAll ? `appendFileSync(${JSON.stringify(options.captureAll)},JSON.stringify({args,input,env:process.env})+'\\n');` : ""}
let result=${JSON.stringify(result)};
${options.results ? `const counter=${JSON.stringify(join(directory,"fake-round.txt"))};let n=0;try{n=Number(readFileSync(counter,'utf8'));}catch{}writeFileSync(counter,String(n+1));result=${JSON.stringify(options.results)}[n]??result;` : ""}
if(${JSON.stringify(options.mode)}==='slow-rounds')await new Promise(r=>setTimeout(r,${options.delayMs ?? 40}));
if(${JSON.stringify(options.mode)}==='envelope-error'){process.stderr.write('PRIVATE_FAKE_SECRET');process.stdout.write(JSON.stringify(result));process.exit(1);}
if(${JSON.stringify(options.mode)}==='truncated'){process.stderr.write('PRIVATE_FAKE_SECRET');process.stdout.write('{"structured_output":');process.exit(0);}
if(${JSON.stringify(options.mode)}==='wait'){setInterval(()=>{},1000);}else if(${JSON.stringify(options.mode)}==='error'){process.stderr.write('PRIVATE_FAKE_SECRET');process.exit(1);}else if(${JSON.stringify(options.mode)}==='oversize'){process.stdout.write('x'.repeat(1100000));}else process.stdout.write(${JSON.stringify(options.mode)}==='invalid'?'invalid-json':streamIn?JSON.stringify({type:'system',subtype:'init'})+'\\n'+JSON.stringify({type:'result',...result})+'\\n':JSON.stringify(result));
`, "utf8");
  return { executable: process.execPath, prefixArgs: [path] };
}

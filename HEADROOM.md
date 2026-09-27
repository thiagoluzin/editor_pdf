# Headroom — Compressão de contexto para agentes de IA

> Instalado em 19/09/2026 · `headroom-ai 0.37.0` · https://github.com/headroomlabs-ai/headroom

O Headroom comprime tudo que os agentes de IA leem (outputs de ferramentas, logs,
JSON, arquivos, histórico) **antes** de chegar ao LLM. Roda 100% local — nenhum
conteúdo é enviado para fora para ser comprimido. Economia típica: 20% em sessões
de código, 60–95% em JSON repetitivo.

## O que foi instalado

| Item | Local |
|---|---|
| CLI + engine (uv tool, env isolado) | `C:\Users\PC\.local\bin\headroom.exe` |
| Proxy local | `http://127.0.0.1:8787` |
| Autostart (login do usuário) | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\headroom-proxy.bat` |

## Clientes configurados (todos apontam para o proxy)

### Claude Code — `~/.claude/settings.json`
```json
"env": { "ANTHROPIC_BASE_URL": "http://127.0.0.1:8787", "ENABLE_TOOL_SEARCH": "true" },
"mcpServers": { "headroom": { "type": "stdio", "command": "C:\\Users\\PC\\.local\\bin\\headroom.exe", "args": ["mcp", "serve"] } }
```
- `ENABLE_TOOL_SEARCH=true` evita que o Claude Code materialize todos os schemas de
  tools no contexto quando usa uma base URL customizada (GH #746).
- MCP `headroom` registra `headroom_retrieve` (recupera originais comprimidos via CCR).

### Codex CLI — `~/.codex/config.toml`
Bloco gerenciado entre os markers `# --- Headroom persistent provider ---` / `end`,
no root do TOML:
```toml
model_provider = "headroom"
openai_base_url = "http://127.0.0.1:8787/v1"
[model_providers.headroom]
base_url = "http://127.0.0.1:8787/v1"
supports_websockets = true
requires_openai_auth = true   # necessário p/ login ChatGPT (auth.json em modo OAuth)
```

### OpenCode — `~/.config/opencode/opencode.jsonc`
Provider `headroom` (`@ai-sdk/openai-compatible` → `http://127.0.0.1:8787/v1`,
modelos `headroom/gpt-4o` e `headroom/gpt-4.1`) + MCP `headroom`.
- Para rotear **também** os providers nativos (anthropic/openai) da sessão, use
  `headroom wrap opencode` (injeta `OPENCODE_CONFIG_CONTENT` com overrides de baseURL).

### Freebuff (este app) — via ambiente do usuário
O Freebuff desktop roda um orchestrator local (bun em
`AppData\Local\Programs\@codebufffreebuff-desktop\resources\orchestrator`) que
**repassa `ANTHROPIC_BASE_URL`** aos processos de agente que ele gerencia. Foi
configurado no ambiente do usuário (`HKCU\Environment`, via `setx`):
```
ANTHROPIC_BASE_URL = http://127.0.0.1:8787
OPENAI_BASE_URL    = http://127.0.0.1:8787/v1
```
⚠️ **É preciso reiniciar o Freebuff** (feche inclusive da bandeja) para o
orchestrator herdar as variáveis — `setx` não afeta processos já rodando.
Verifique dentro de uma sessão nova com `echo $ANTHROPIC_BASE_URL`.
Como o valor é herdado por todo processo novo, isso também cobre Freebuff,
harnesses, scripts e SDKs sem configuração adicional.

### Backups (restauração byte-a-byte)
```
~/.claude/settings.json.pre-headroom-20260919-231416
~/.codex/config.toml.pre-headroom-20260919-231416
~/.config/opencode/opencode.jsonc.pre-headroom-20260919-231416
```

## Comandos úteis

```bash
headroom doctor      # health check (deve mostrar proxy + claude + codex = pass)
headroom dashboard   # painel ao vivo de economia (proxy rodando)
headroom perf        # estatísticas de compressão
headroom savings     # economia do seu tráfego real
headroom output-savings  # economia de tokens de SAÍDA (estimado)
headroom update      # atualiza (detecta uv tool automaticamente)
```

## Para qualquer outro cliente/harness (Freebuff, scripts, SDKs)

Aponte para o proxy — não precisa de mais nada (por sessão):
```bash
# Anthropic-compatible
ANTHROPIC_BASE_URL=http://127.0.0.1:8787 <seu-comando>
# OpenAI-compatible
OPENAI_BASE_URL=http://127.0.0.1:8787/v1 <seu-comando>
```
Já aplicado no nível do usuário (herdado por todo processo novo, via `setx`,
veja seção Freebuff acima). Para reverter:
```powershell
reg delete "HKCU\Environment" /v ANTHROPIC_BASE_URL /f
reg delete "HKCU\Environment" /v OPENAI_BASE_URL /f
```
⚠️ O valor no ambiente do usuário afeta **todo** processo novo da conta. Se
alguma ferramenta reclamar de proxy inesperado, remova as variáveis (comandos
acima) e use o export por sessão apenas nos clientes que você quiser.

## Desligar o output shaper / opções de runtime

```bash
export HEADROOM_OUTPUT_SHAPER=1   # reduz tokens de saída (off por default)
headroom proxy --port 8787        # valor lido a cada request; hot-sync via wrap
```

## Como remover tudo

1. Restaure os 3 backups listados acima (apague o arquivo atual e renomeie o backup).
2. Apague `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\headroom-proxy.bat`.
3. `uv tool uninstall headroom-ai` (remove CLI + env isolado).
4. Mata o proxy: `taskkill /IM headroom.exe /F`.

Observação: o `headroom unwrap <tool>` oficial só desfaz wraps feitos pelo próprio
`headroom wrap` (marcados com wrap marker). Como instalamos via config persistente
sem admin, a restauração é pelos backups.

## Solução de problemas

- **Proxy não está rodando**: rode o `.bat` do Startup manualmente ou
  `headroom proxy --port 8787`. O `doctor` confirma.
- **Claude sem `/remote-control` (`/rc`)**: gate do próprio Claude Code v2.1.196+
  com base URL custom — o Headroom não pode reativar. Use Claude sem o Headroom
  nas sessões que precisarem de RC.
- **Janela 1M no Claude**: `headroom wrap claude --1m` (opt-in, restaura o gate #1158).
- **Sem AVX2**: Headroom degrada para BM25/heurística em vez de crashar.
- **SSL corporativo**: ver seção "Corporate networks" do README upstream.

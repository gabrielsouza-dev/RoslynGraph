# CLAUDE.md

Guia para agentes (Claude Code etc.) trabalhando neste repositório.

## Convenções

- **Código em inglês** (tipos, membros, variáveis, nomes de testes, mensagens de erro de API/MCP).
- **Comentários e documentação em português** (`//`, `///`, `docs/`, README).
- **Commits com prefixo** (Conventional Commits): `feat:`, `fix:`, `refactor:`, `test:`, `docs:`, `chore:`, `build:`.
  Mensagem em português, curta, no imperativo. Ex.: `fix: diferencia overloads no id de símbolo`.
- Commitar a cada progresso estável (build verde + testes verdes), em branch de feature, nunca direto na `main`.
- **TDD nas partes críticas** (veja `docs/testing.md`): teste vermelho → implementação → refatoração.
  Todo defeito corrigido ganha um teste de regressão.
- Bibliotecas (`RoslynGraph`, plugins) **nunca escrevem em `Console`**: o servidor MCP usa stdout como canal do protocolo.

## Comandos

```bash
dotnet build RoslynGraphCLI.slnx
dotnet test RoslynGraph.Tests                                   # todos os testes
dotnet test RoslynGraph.Tests --filter "Category!=Integration"  # só testes rápidos (sem MSBuild/processos)
dotnet run --project RoslynGraphCLI -- --path=samples/SampleApp/SampleApp.slnx
dotnet run --project RoslynGraph.Mcp -- --path=samples/SampleApp/SampleApp.slnx
```

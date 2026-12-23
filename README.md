# LimpadorTurbo

App de limpeza para Windows em C#/.NET 8 (interface gráfica premium + CLI). Projeto próprio, inspirado no
comportamento de ferramentas como o Mole, sem reutilização de código de terceiros.

## Uso

    LimpadorTurbo clean           Dry-run (padrão): lista o que seria enviado pra Lixeira, não altera nada
    LimpadorTurbo clean --apply   Lista, pede confirmação digitando SIM e envia pra Lixeira com log
    LimpadorTurbo --version
    LimpadorTurbo --help

Alvos únicos (v0.1/v0.2): `%LOCALAPPDATA%\Temp` e `%LOCALAPPDATA%\CrashDumps`,
só arquivos com mais de 7 dias (data mais recente entre criação e modificação).
Pastas nunca são removidas. O espaço só é liberado ao esvaziar a Lixeira.
Log de cada `--apply` em `%LOCALAPPDATA%\LimpadorTurbo\logs\`.

## Segurança

- Dry-run é o padrão; `--apply` exige digitar `SIM` e se recusa a rodar como administrador.
- Exclusão só pra Lixeira via `IFileOperation`
  (`FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOF_NO_UI`, thread STA); sucesso só com
  `S_OK` + item criado na Lixeira. Nunca exclusão permanente silenciosa.
- Pula arquivo se: unidade não fixa local, Lixeira desativada (`NukeOnDelete`),
  arquivo maior/igual à cota (`MaxCapacity`), arquivo em uso, ou qualquer erro
  (vira SKIP reportado, sem abortar o lote).
- `PathGuard` é o único juiz: raízes montadas via `LocalApplicationData`
  (nunca a variável `TEMP`), recusa UNC/`\\?\`/ADS/`..`/nome 8.3/ponto ou espaço
  final, reparse point (junction/symlink/mount point) em qualquer nível,
  hardlink com mais de um link, e caminho final divergente. Revalida cada
  arquivo imediatamente antes de excluir (anti-TOCTOU); apagado ⊆ lista exibida.
- Log é fail-closed: se o log não gravar, nada é apagado.

## Build e testes

Requer .NET 8 SDK. Na raiz da solução:

    dotnet build
    dotnet test

Rode primeiro o dry-run e revise a lista antes de qualquer `--apply`:

    dotnet run --project src/LimpadorTurbo -- clean

## Estado v0.1.0 (21/12/2026)

Implementado: `clean` dry-run, `clean --apply` com confirmação `SIM` e log,
Targets/Scanner/PathGuard/Deleter, Lixeira via `IFileOperation`, testes xUnit
(PathGuard, Scanner, Deleter em sandbox, incluindo junction/symlink, TOCTOU,
hardlink, raiz adulterada e fail-closed de log/Lixeira).

Verificado na VM de desenvolvimento (Linux): `dotnet build` com 0 warnings e
0 erros; lógica exercitada por harness executável em sandbox (28 verificações,
todas passando) porque o `dotnet test` trava no testhost naquela VM.
Pendente na máquina Windows: rodar `dotnet test`, o dry-run real e revisar a
lista antes do primeiro `--apply` (a Lixeira via COM só existe no Windows).

Revisões da equipe (21/12/2026): Grok (QA) não achou furo crítico restante nos
top 5; riscos residuais são de timing no Windows real (janela TOCTOU entre a
revalidação final e o `IFileOperation`, corrida de hardlink, políticas de
grupo/OneDrive não detectadas) — mitigados pela revalidação colada na exclusão
e pelo sucesso só com item criado na Lixeira. Claude (gerente) aprovou entregar
pra teste no Windows em dry-run; `--apply` em dados reais só depois de
`dotnet test` passar no Windows e de um teste em VM/Windows Sandbox (junction
pra Documentos intacto, arquivo em uso pulado, elegível aparece na Lixeira e
restaura, arquivo maior que a cota sem chave de registro não vira exclusão
permanente). Compare o total do dry-run com a capacidade da Lixeira: lote
grande pode expulsar itens antigos dela de vez.

## v0.2

- Interface gráfica escura com abas **Limpar** e **Restaurar**, seletor de unidade
  (limpeza só onde há alvo seguro), alvos Temp/CrashDumps, idade mínima 7/14/30 dias,
  progresso e cancelamento, seleção individual de arquivos.
- Itens excluídos pelo app podem ser **restaurados pelo próprio app** (histórico em
  `%LOCALAPPDATA%\LimpadorTurbo\deletions.jsonl` cruzado com a Lixeira do Windows;
  nunca sobrescreve). A aba Restaurar não é backup: o Sensor de Armazenamento do
  Windows pode esvaziar itens antigos da Lixeira.
- Exclusão permanente é abortada antes de acontecer; lote que estouraria a cota da
  Lixeira é bloqueado.
- CI (GitHub Actions, windows-latest): build, testes (incluindo integração real
  reciclar → listar → restaurar no fuso de Brasília), publish single-file e smoke
  test que abre o exe e captura print da tela.

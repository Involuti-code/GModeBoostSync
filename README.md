# GModeBoostSync

Sincronizador nativo e ultraleve para notebooks **Dell G15 / G-Series (AWCC 6.x)** que integra o **Botão G (`F9` / `Fn + F9`)** diretamente ao **Turbo Boost da CPU (`PERFBOOSTMODE`)** no Windows — mantendo **um único plano de energia**, boot frio (sem picos de 90°C) e desempenho máximo de CPU + GPU + ventoinhas sob demanda com um único aperto de tecla.

![Windows 10/11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?style=flat-square)
![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8%20(Nativo)-512BD4?style=flat-square)
![Zero Admin](https://img.shields.io/badge/Privil%C3%A9gios-Sem%20Admin-2EA043?style=flat-square)
![License MIT](https://img.shields.io/badge/Licen%C3%A7a-MIT-blue?style=flat-square)

---

## 1. O Problema (Por que este projeto nasceu)

Este projeto surgiu a partir de um diagnóstico real em um **Dell G15 5525** (`AMD Ryzen 7 6800H` 8C/16T + `NVIDIA RTX 3060 Laptop` + **Alienware Command Center 6.12**):

1. **Picos imediatos de 90°C logo ao ligar o computador:**
   Mesmo sem nenhum jogo aberto, a temperatura da CPU saltava para **~90°C** nos primeiros minutos após o boot. A investigação mostrou que o Windows estava com o parâmetro oculto **`PERFBOOSTMODE` em `2` (Agressivo)** — jogando voltagem (~1,4 V) e clock no teto (~4,7 GHz) durante toda a carga inicial de serviços (Windows Defender, subagentes do AWCC/Dell e drivers de vídeo), agravado pelo dissipador térmico compartilhado com a RTX 3060.

2. **O dilema entre boot frio e desempenho em jogos:**
   * Travar o plano de energia em **`PERFBOOSTMODE = 0` (Desabilitado)** limitava o Ryzen 7 6800H ao clock base (**3,2 GHz**), derrubando instantaneamente os picos de temperatura no boot em **15°C a 25°C** — mesmo quando a CPU encostava em 100% de uso.
   * **O problema:** quando você quer jogar e aperta o **Botão G (`F9` / `Fn + F9`)** do Dell G15, o AWCC 6.x dispara as **ventoinhas a 100%** e libera os **limites de TDP/TGP da placa-mãe** via EC/WMI, **mas NÃO reabilita o `PERFBOOSTMODE` no Windows**! Sem intervenção manual, a CPU continuaria travada em 3,2 GHz mesmo com o G-Mode ligado.
   * Ter que ficar trocando manualmente de plano de energia no Windows toda vez antes e depois de jogar era pouco prático.

3. **Um obstáculo técnico do Windows / NTFS:**
   O serviço `AWPerformance.SCSubAgent` registra em tempo real no log `C:\ProgramData\Dell\AWPerformance.SCSubAgent\AWPerformance.SCSubAgent.*.log` toda troca do Botão G (`RaiseGKModeChange [True]` / `[False]`). Porém, como o processo mantém o *handle* do arquivo aberto continuamente sem fechá-lo, o `FileSystemWatcher` tradicional do .NET **não recebe eventos imediatos do NTFS** quando novas linhas são escritas — exigindo uma estratégia de *tail* incremental confiável.

---

## 2. O Projeto (`GModeBoostSync`)

O **GModeBoostSync** resolve o problema inteiro em um executável nativo C# (`WinExe`, ~12 KB, sem janela piscando, sem dependências externas e **sem exigir privilégios de Administrador**).

Com ele, você usa **apenas um plano de energia no Windows**, e o **Botão G** do teclado passa a controlar tudo de uma vez:

```mermaid
flowchart LR
    A["Boot / Uso Normal<br/>Botão G DESLIGADO"] -->|"PERFBOOSTMODE = 0<br/>Clock base (3,2 GHz)"| B["Notebook frio e silencioso<br/>Sem picos de 90°C no boot"]
    B -->|"Aperta Botão G (F9 / Fn+F9)<br/>RaiseGKModeChange [True]"| C["AWCC: Fans 100% + TDP/TGP Máx<br/>GModeBoostSync: PERFBOOSTMODE = 2<br/>(Boost 4,7 GHz + sem teto MHz)"]
    C -->|"Aperta Botão G novamente<br/>RaiseGKModeChange [False]"| B
    C -.->|"Desligar / Reiniciar<br/>(SessionEnding)"| D["Força PERFBOOSTMODE = 0<br/>Próximo boot já sobe frio"]
```

### Como funciona por baixo dos panos (Arquitetura v2)
* **Leitura incremental (*tail*) a cada `400 ms`:** acompanha o ponteiro `EOF` do arquivo ativo em `C:\ProgramData\Dell\AWPerformance.SCSubAgent\AWPerformance.SCSubAgent.*.log` aberto com `FileShare.ReadWrite | FileShare.Delete` (nunca trava nem interfere no AWCC).
* **Detecção de rotação de logs:** verifica periodicamente (~10 s) se o AWCC rotacionou entre `00.log`, `01.log`, `02.log` e `03.log`, migrando automaticamente para o mais recente.
* ***Debounce* de `200 ms`:** absorve micro-rebotes da tecla G (no AWCC 6 observamos transições rápidas de ~138 ms entre `False` e `True`), aplicando sempre o estado final real.
* **Filtro de timestamp pós-boot (`GetTickCount64`):** ignora eventos antigos de sessões anteriores gravados no log, garantindo que o boot sempre comece no modo frio (`0`).
* **Proteção no encerramento (`SystemEvents.SessionEnding`):** caso você desligue ou reinicie o notebook com o Botão G ainda ligado, o programa força `PERFBOOSTMODE = 0` antes de sair para o próximo boot já subir frio.
* **Execução invisível e segura:** chama `powercfg.exe` com `CreateNoWindow = true` (não pisca terminal nem tira o foco de jogos em tela cheia) e garante instância única via `Mutex`.

### Desempenho real medido em produção (Dell G15 5525)
| Métrica | Resultado medido |
|---|---|
| **Memória RAM** | `~21 – 24 MB` |
| **Uso de CPU** | `< 0,01%` (`1,17 s` acumulados em 13 minutos) |
| **Latência de resposta do Botão G** | `< 0,5 s` (`powercfg rc=0`) |
| **Privilégios necessários** | Usuário comum (sem UAC / sem Admin) |
| **Persistência entre boots** | `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run` |

---

## 3. Requisitos
* Notebook **Dell G15 / G-Series** com **Alienware Command Center (AWCC 6.x)** instalado (que grava logs em `C:\ProgramData\Dell\AWPerformance.SCSubAgent\`).
* **Windows 10 ou Windows 11** (64 bits) — utiliza o compilador `.NET Framework 4.8` (`csc.exe`) já embutido no sistema, sem precisar instalar Visual Studio ou SDKs.

---

## 4. Instalação (Compilação Local em 1 Comando)

Por transparência e segurança, este repositório contém **apenas o código-fonte** (sem binários `.exe` pré-compilados). O script de instalação compila o executável nativamente na sua máquina em menos de 2 segundos, registra no logon do usuário e já inicia em segundo plano:

```powershell
git clone https://github.com/Involuti-code/GModeBoostSync.git
cd GModeBoostSync
powershell -ExecutionPolicy Bypass -File .\Instalar_GModeBoostSync.ps1
```

### Verificar funcionamento em tempo real
Aperte o **Botão G (`F9` / `Fn + F9`)**, espere ~2 segundos e aperte novamente para desligar. Depois confira o arquivo `gmode_sync.log` gerado na pasta do projeto:

```powershell
Get-Content .\gmode_sync.log -Tail 10
```

Saída esperada:
```text
2026-12-19 19:52:55.187 | Aplicado PERFBOOSTMODE=2 (GKey (Botao G LIGADO)) | powercfg rc=0
2026-12-19 19:52:56.496 | Aplicado PERFBOOSTMODE=0 (Normal (Botao G DESLIGADO)) | powercfg rc=0
```

---

## 5. Personalização

No topo de [`GModeBoostSync.cs`](./GModeBoostSync.cs) você pode ajustar os modos do `PERFBOOSTMODE`:

```csharp
// 0 = Desabilitado | 1 = Habilitado | 2 = Agressivo
// 3 = Habilitado para Eficiência | 4 = Eficiência Agressiva
private const int BoostOffMode = 0;
private const int BoostOnMode = 2;
```

Após editar, basta rodar `.\Instalar_GModeBoostSync.ps1` novamente para recompilar e reiniciar o monitor automaticamente.

---

## 6. Desinstalação

Para encerrar o processo, remover da inicialização do Windows e restaurar o Turbo Boost para o padrão (`2` — Agressivo):

```powershell
powershell -ExecutionPolicy Bypass -File .\Desinstalar_GModeBoostSync.ps1
```

---

## 7. Estrutura do Repositório

```text
GModeBoostSync/
├── GModeBoostSync.cs                # Código-fonte principal (C# / .NET Framework 4.8)
├── Instalar_GModeBoostSync.ps1      # Compila localmente, registra no logon e inicia
├── Desinstalar_GModeBoostSync.ps1   # Encerra, remove do logon e restaura boost padrão
├── .gitignore                       # Mantém binários locais e logs fora do Git
├── LICENSE                          # Licença MIT
└── README.md                        # Documentação do problema e da solução
```

---

## Licença

Distribuído sob a licença **MIT**. Veja o arquivo [`LICENSE`](./LICENSE) para mais detalhes.

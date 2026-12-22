# Benson com o plano Claude

Versão modificada do [Benson](https://github.com/kenveroworks/benson) 0.5.14, de Kenvero, sob licença MIT (arquivo `LICENSE`).

## O que mudou
- Novo provedor **Claude plan**: usa a sua assinatura pelo Claude Code instalado no Mac, sem chave de API.
- Escolha de modelo: Haiku 5.5, Sonnet 5.6 ou Opus 5.6.
- Uso do plano em Settings > Activity e no menu do Benson.
- Esta cópia não se atualiza para o Benson original, para não apagar as mudanças.

## Antes de abrir
1. Instale o Claude Code: https://code.claude.com/docs/en/setup
2. No Terminal, rode `claude auth login` e entre com a sua conta.

## Instalar
- **Com Xcode no Mac:** dê dois cliques em `Instalar Benson.command`.
- **Pelo GitHub, sem Xcode:** aba Actions > Montar meu Benson > Run workflow, e baixe `Benson-Claude`.

Depois, em Settings > Model & Keys, escolha **Claude plan**.

Para falar em português: Settings > Voice, modelo **Multilingual (Ultra)**. Digitando, o português funciona direto.

É para uso pessoal, com a sua própria conta Claude.

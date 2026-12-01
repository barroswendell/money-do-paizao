# Money do Paizão

Projeto de organização das finanças familiares e controle de empréstimos.

## Juros dos empréstimos

Os juros mensais são uma porcentagem do valor emprestado. O atraso diário é um valor fixo em reais, somado uma vez por dia a partir do dia seguinte ao vencimento, sem juros sobre juros. Por exemplo: R$ 100,00 com juros mensais de 40% deve R$ 140,00 até o vencimento; com diário de R$ 10,00, deve R$ 150,00 após um dia e R$ 160,00 após dois dias de atraso.

Pagar somente os juros cobra os juros mensais e todos os diários acumulados, mantém o principal em aberto e acerta o mês do pagamento. O próximo vencimento ocorre no mês seguinte, no dia contratado (ou no último dia do mês, se necessário). Os juros mensais voltam no mês seguinte e o diário volta a contar após esse novo vencimento. A quitação cobra o principal e todos os juros devidos.

Empréstimos em aberto permitem corrigir o diário em reais mesmo quando já possuem pagamentos. A correção recalcula todos os dias de atraso desde o vencimento atual, preserva os pagamentos anteriores e registra no histórico o responsável, a data, os valores anterior e novo e o efeito no saldo. Outros termos ficam bloqueados após o primeiro pagamento; após a quitação, apenas a observação pode ser alterada.

## Estrutura

- `Api`: solução .NET 10 com DDD em camadas, EF Core e PostgreSQL.
- `Frontend/MoneyDoPaizao.Mobile`: aplicativo React Native com Expo.

## Banco de dados

Com o Docker instalado, suba o PostgreSQL na raiz do projeto:

```bash
docker compose up -d
```

A API usa a conexão local configurada em `Api/src/MoneyDoPaizao.Api/appsettings.json`. Ao iniciar, ela cria a estrutura inicial do banco e faz o seed do administrador de desenvolvimento.

## Administrador de desenvolvimento

- E-mail: `admin@moneydopaizao.local`
- Senha: `Admin@123`

Altere esses valores antes de qualquer ambiente compartilhado ou de produção.

## API

```bash
dotnet run --project Api/src/MoneyDoPaizao.Api
```

Endpoints iniciais:

- `POST /api/auth/login`
- `POST /api/auth/register`
- `GET /health`

## Aplicativo

Dentro de `Frontend/MoneyDoPaizao.Mobile`:

```bash
npm install
npm start
```

Por padrão, o app usa `http://10.0.2.2:5000/api`, endereço da API visto pelo emulador Android. Para outro ambiente, defina `EXPO_PUBLIC_API_URL` antes de iniciar o Expo.

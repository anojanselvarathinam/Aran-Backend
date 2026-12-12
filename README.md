# Aran-Backend
ASP.Net

## Chatbot Gemini proxy (NearFix / RescueLink)

The Flutter chatbots call `POST /api/assistant/nearfix/chat` and
`POST /api/assistant/rescuelink/classify` for online (Gemini) answers.
Set these on the server only (never in the app or in git):

- `GEMINI_API_KEY` – Google AI Studio key (required for online mode)
- `GEMINI_MODEL` – optional, default `gemini-2.5-flash`

Without the key the endpoints return 503 and both chatbots keep working
offline with their local rule-based engines. `GET /api/assistant/health`
shows whether the key is configured.

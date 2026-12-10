using System.Runtime.CompilerServices;

// Der dependency-freie Harness in tests/dashboard-api prüft das JWT-Minting gegen echte Typen.
[assembly: InternalsVisibleTo("dashboard-api-checks")]

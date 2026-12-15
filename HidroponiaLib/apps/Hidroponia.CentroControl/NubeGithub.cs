using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Hidroponia.CentroControl;

/// <summary>Sube archivos JSON a un repositorio de GitHub con la API de contenidos
/// (PUT /repos/{dueño}/{repo}/contents/{ruta}). Los datos van a la rama «datos» para que cada
/// subida no vuelva a publicar el sitio de GitHub Pages; la página los lee desde
/// raw.githubusercontent.com. El token solo tiene permiso de contenidos sobre ESTE repositorio.</summary>
public sealed class NubeGithub : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _repo, _rama;
    private readonly Dictionary<string, string> _sha = new();   // solo lo usa la tarea de subida activa

    public NubeGithub(string token, string repo, string rama)
    {
        _repo = repo;
        _rama = rama;
        // GITHUB_API solo se usa en pruebas (servidor simulado); en la Raspberry siempre es api.github.com
        var api = Environment.GetEnvironmentVariable("GITHUB_API") ?? "https://api.github.com/";
        _http = new HttpClient { BaseAddress = new Uri(api), Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("hidroponia-firulais/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public string UrlDatos(string ruta) => $"https://raw.githubusercontent.com/{_repo}/{_rama}/{ruta}";

    public async Task SubirAsync(string ruta, string contenido, string mensaje, CancellationToken token)
    {
        for (int intento = 0; intento < 2; intento++)
        {
            if (!_sha.ContainsKey(ruta) || intento > 0) await ObtenerShaAsync(ruta, token);
            var cuerpo = new Dictionary<string, object?>
            {
                ["message"] = mensaje,
                ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(contenido)),
                ["branch"] = _rama
            };
            if (_sha.TryGetValue(ruta, out var sha)) cuerpo["sha"] = sha;

            using var resp = await _http.PutAsync($"repos/{_repo}/contents/{ruta}",
                new StringContent(JsonSerializer.Serialize(cuerpo), Encoding.UTF8, "application/json"), token);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(token));
                _sha[ruta] = doc.RootElement.GetProperty("content").GetProperty("sha").GetString()!;
                return;
            }
            // 409/422: el sha cambió (alguien editó el archivo) → se vuelve a pedir y se reintenta una vez
            if (resp.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity && intento == 0) continue;
            throw new HttpRequestException($"GitHub respondió {(int)resp.StatusCode} al subir {ruta}");
        }
    }

    private async Task ObtenerShaAsync(string ruta, CancellationToken token)
    {
        using var resp = await _http.GetAsync($"repos/{_repo}/contents/{ruta}?ref={_rama}", token);
        if (resp.StatusCode == HttpStatusCode.NotFound) { _sha.Remove(ruta); return; }   // archivo nuevo
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Token de GitHub inválido o vencido");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(token));
        _sha[ruta] = doc.RootElement.GetProperty("sha").GetString()!;
    }

    public void Dispose() => _http.Dispose();
}

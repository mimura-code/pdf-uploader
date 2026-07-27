using Microsoft.AspNetCore.Mvc;
using System.Collections.Concurrent;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDirectoryBrowser();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

var storagePath = Path.Combine(app.Environment.ContentRootPath, "UploadedPdfs");
if (!Directory.Exists(storagePath))
{
    Directory.CreateDirectory(storagePath);
}

var pdfDatabase = new ConcurrentDictionary<string, PdfItem>();
var idCounter = 16655;

// 1. アップロードAPI
app.MapPost("/api/upload", async (HttpRequest request) =>
{
    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    var comment = form["comment"].ToString();
    var deleteKey = form["deleteKey"].ToString();
    var passKey = form["passKey"].ToString();

    if (file == null || file.ContentType != "application/pdf")
    {
        return Results.BadRequest("PDFファイルを指定してください。");
    }

    var id = Interlocked.Increment(ref idCounter).ToString();
    var savedFileName = $"{id}.pdf";
    var filePath = Path.Combine(storagePath, savedFileName);

    using (var stream = new FileStream(filePath, FileMode.Create))
    {
        await file.CopyToAsync(stream);
    }

    var requestUrl = $"{request.Scheme}://{request.Host}";
    var viewUrl = $"{requestUrl}/cgi-bin/upload1/upload.cgi?get={id}";

    var item = new PdfItem
    {
        Id = id,
        FileName = $"{id}.pdf",
        OriginalName = file.FileName,
        SizeKb = (int)(file.Length / 1024),
        Comment = comment,
        DeleteKey = deleteKey,
        PassKey = passKey,
        ViewCount = 0,
        CreatedAt = DateTime.Now.ToString("yyyy/MM/dd-HH:mm"),
        MimeType = file.ContentType,
        Url = viewUrl
    };

    pdfDatabase[id] = item;
    return Results.Ok();
});

// 2. 一覧取得API
app.MapGet("/api/list", () =>
{
    var list = pdfDatabase.Values.OrderByDescending(x => x.Id).Select(x => new
    {
        id = x.Id,
        fileName = x.FileName,
        originalName = x.OriginalName,
        sizeKb = x.SizeKb,
        comment = x.Comment,
        viewCount = x.ViewCount,
        createdAt = x.CreatedAt,
        mimeType = x.MimeType,
        url = x.Url,
        hasPassKey = !string.IsNullOrEmpty(x.PassKey)
    }).ToList();

    return Results.Ok(list);
});

// 3. CGI形式アクセス処理 (暗証キー入力画面 ＆ PDF表示処理)
app.MapGet("/cgi-bin/upload1/upload.cgi", ([FromQuery] string get, [FromQuery] string? pass, HttpContext httpContext) =>
{
    if (string.IsNullOrEmpty(get) || !pdfDatabase.TryGetValue(get, out var item))
    {
        return Results.NotFound("ファイルが見つかりません。");
    }

    // 暗証キー判定
    if (!string.IsNullOrEmpty(item.PassKey))
    {
        if (string.IsNullOrEmpty(pass) || item.PassKey != pass)
        {
            var errorMessage = !string.IsNullOrEmpty(pass) ? "<p style='color:red;'>暗証キーが正しくありません。</p>" : "";

            var html = $@"
<!DOCTYPE html>
<html lang='ja'>
<head>
    <meta charset='UTF-8'>
    <title>暗証キー認証</title>
    <style>
        body {{
            background-color: #fcf2d9;
            font-family: sans-serif;
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            height: 100vh;
            margin: 0;
        }}
        .container {{
            text-align: center;
        }}
        h2 {{
            font-size: 20px;
            margin-bottom: 25px;
            font-weight: normal;
        }}
        .form-group {{
            display: flex;
            justify-content: center;
            align-items: center;
            gap: 10px;
            margin-bottom: 40px;
        }}
        input[type='password'] {{
            padding: 5px;
            font-size: 16px;
            width: 220px;
            border: 1px solid #777;
        }}
        .btn {{
            padding: 4px 15px;
            font-size: 15px;
            background-color: #e1e1e1;
            border: 1px solid #777;
            cursor: pointer;
        }}
        .btn:hover {{
            background-color: #d0d0d0;
        }}
    </style>
</head>
<body>
    <div class='container'>
        <h2>暗証キーを入力してください。</h2>
        {errorMessage}
        <form method='get' action='/cgi-bin/upload1/upload.cgi' class='form-group'>
            <input type='hidden' name='get' value='{get}'>
            <input type='password' name='pass' required autofocus>
            <button type='submit' class='btn'>認証</button>
        </form>
        <div>
            <button class='btn' onclick='window.close()'>閉じる</button>
        </div>
    </div>
</body>
</html>";
            return Results.Content(html, "text/html; charset=utf-8");
        }
    }

    var filePath = Path.Combine(storagePath, $"{get}.pdf");
    if (!File.Exists(filePath))
    {
        return Results.NotFound();
    }

    Interlocked.Increment(ref item.ViewCount);
    httpContext.Response.Headers.Append("Content-Disposition", $"inline; filename=\"{item.FileName}\"");
    return Results.File(filePath, "application/pdf");
});

// 4. 削除API（削除キー必須化）
app.MapPost("/api/delete/{id}", async (string id, HttpRequest request) =>
{
    var form = await request.ReadFormAsync();
    var inputDeleteKey = form["deleteKey"].ToString();

    if (pdfDatabase.TryGetValue(id, out var item))
    {
        // 削除キーが空で登録されていた場合は削除不可
        if (string.IsNullOrEmpty(item.DeleteKey))
        {
            return Results.BadRequest("このファイルには削除キーが設定されていないため削除できません。");
        }

        // キーが一致した場合のみ削除
        if (item.DeleteKey == inputDeleteKey)
        {
            var filePath = Path.Combine(storagePath, $"{id}.pdf");
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
            pdfDatabase.TryRemove(id, out _);
            return Results.Ok();
        }
    }
    return Results.BadRequest("削除キーが一致しません。");
});

app.Run();

public class PdfItem
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public int SizeKb { get; set; }
    public string Comment { get; set; } = "";
    public string DeleteKey { get; set; } = "";
    public string PassKey { get; set; } = "";
    public int ViewCount;
    public string CreatedAt { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string Url { get; set; } = "";
}
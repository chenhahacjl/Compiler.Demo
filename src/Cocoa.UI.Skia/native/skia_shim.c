// libCocoaUISkia.dll —— System.UI.Skia 的 C shim（自研，无 Skia 头文件/SDK）。
// 运行时 LoadLibraryW("libSkiaSharp.dll") + GetProcAddress，只用 C ABI。
// 导出约定：WINAPI（x86 __stdcall；x64 统一）。SkiaSharp 内部调用为 cdecl。
//
// 管线：CreateDIBSection(32bpp BGRA, top-down) → sk_surface_new_raster_direct
//       → canvas_clear / draw_vertices / draw_text_blob → SetDIBitsToDevice。
//
// 构建：见 tools/build-ui-shim.cmd（MinGW x64；x86 用 32 位工具链）。

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commdlg.h>
#include <shlobj.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

#define API __declspec(dllexport)

// ---------------------------------------------------------------------------
// SkiaSharp 2.88.9 C ABI 结构（与 binding/Binding/SkiaApi.generated.cs 对齐）
// ---------------------------------------------------------------------------

typedef void* sk_surface_t;
typedef void* sk_canvas_t;
typedef void* sk_paint_t;
typedef void* sk_typeface_t;
typedef void* sk_font_t;
typedef void* sk_vertices_t;
typedef void* sk_textblob_t;
typedef void* sk_textblob_builder_t;

typedef struct { float x, y; } sk_point_t;
typedef struct { float left, top, right, bottom; } sk_rect_t;

// 注意字段顺序：colorspace 在 width/height 之前（generated.cs 结构体序）。
typedef struct {
    void*    colorspace;
    int32_t  width;
    int32_t  height;
    int32_t  colorType;   // SKColorTypeNative: BGRA_8888 = 6
    int32_t  alphaType;   // SKAlphaType: Premul = 2
} sk_imageinfo_t;

typedef struct {
    void* glyphs;   // uint16_t*
    void* pos;      // float*
    void* utf8text; // char*
    void* clusters; // uint32_t*
} sk_runbuffer_t;

enum { SK_COLORTYPE_BGRA8888 = 6 };
enum { SK_ALPHATYPE_PREMUL = 2 };
enum { SK_BLENDMODE_SRCOVER = 3 };
enum { SK_VERTEXMODE_TRIANGLES = 0 };
enum { SK_TEXTENCODING_UTF8 = 0 };

// ---------------------------------------------------------------------------
// 动态导入函数指针（全部 __cdecl）
// ---------------------------------------------------------------------------

typedef sk_surface_t (__cdecl *fn_surface_new_raster_direct)(sk_imageinfo_t*, void*, size_t, void*, void*, void*);
typedef sk_canvas_t  (__cdecl *fn_surface_get_canvas)(sk_surface_t);
typedef void         (__cdecl *fn_surface_unref)(sk_surface_t);

typedef void (__cdecl *fn_canvas_clear)(sk_canvas_t, uint32_t);
typedef void (__cdecl *fn_canvas_draw_vertices)(sk_canvas_t, sk_vertices_t, int, sk_paint_t);
typedef void (__cdecl *fn_canvas_draw_text_blob)(sk_canvas_t, sk_textblob_t, float, float, sk_paint_t);
typedef void (__cdecl *fn_canvas_flush)(sk_canvas_t);
typedef int  (__cdecl *fn_canvas_save)(sk_canvas_t);
typedef void (__cdecl *fn_canvas_restore)(sk_canvas_t);
typedef void (__cdecl *fn_canvas_clip_rect)(sk_canvas_t, sk_rect_t*, int, int);

typedef sk_vertices_t (__cdecl *fn_vertices_make_copy)(int, int, sk_point_t*, sk_point_t*, uint32_t*, int, uint16_t*);
typedef void          (__cdecl *fn_vertices_unref)(sk_vertices_t);

typedef sk_paint_t (__cdecl *fn_paint_new)(void);
typedef void       (__cdecl *fn_paint_delete)(sk_paint_t);
typedef void       (__cdecl *fn_paint_set_color)(sk_paint_t, uint32_t);
typedef void       (__cdecl *fn_paint_set_antialias)(sk_paint_t, int);

typedef sk_typeface_t (__cdecl *fn_typeface_create_from_file)(const char*, int);
typedef void          (__cdecl *fn_typeface_unref)(sk_typeface_t);

typedef sk_font_t (__cdecl *fn_font_new)(void);
typedef sk_font_t (__cdecl *fn_font_new_with_values)(sk_typeface_t, float, float, float);
typedef void      (__cdecl *fn_font_delete)(sk_font_t);
typedef void      (__cdecl *fn_font_set_size)(sk_font_t, float);
typedef void      (__cdecl *fn_font_set_subpixel)(sk_font_t, int);
typedef void      (__cdecl *fn_font_set_edging)(sk_font_t, int);
typedef int       (__cdecl *fn_font_text_to_glyphs)(sk_font_t, const void*, size_t, int, uint16_t*, int);
typedef void      (__cdecl *fn_font_get_xpos)(sk_font_t, const uint16_t*, int, float*, float);
typedef float     (__cdecl *fn_font_measure_text)(sk_font_t, const void*, size_t, int, sk_rect_t*, sk_paint_t);

typedef sk_textblob_builder_t (__cdecl *fn_textblob_builder_new)(void);
typedef void                  (__cdecl *fn_textblob_builder_delete)(sk_textblob_builder_t);
typedef void                  (__cdecl *fn_textblob_builder_alloc_run_pos_h)(sk_textblob_builder_t, sk_font_t, int, float, sk_rect_t*, sk_runbuffer_t*);
typedef sk_textblob_t         (__cdecl *fn_textblob_builder_make)(sk_textblob_builder_t);
typedef void                  (__cdecl *fn_textblob_unref)(sk_textblob_t);

// ---------------------------------------------------------------------------
// 上下文
// ---------------------------------------------------------------------------

typedef struct {
    HMODULE skia;

    fn_surface_new_raster_direct surface_new_raster_direct;
    fn_surface_get_canvas        surface_get_canvas;
    fn_surface_unref             surface_unref;

    fn_canvas_clear              canvas_clear;
    fn_canvas_draw_vertices      canvas_draw_vertices;
    fn_canvas_draw_text_blob     canvas_draw_text_blob;
    fn_canvas_flush              canvas_flush;
    fn_canvas_save               canvas_save;
    fn_canvas_restore            canvas_restore;
    fn_canvas_clip_rect          canvas_clip_rect;

    fn_vertices_make_copy        vertices_make_copy;
    fn_vertices_unref            vertices_unref;

    fn_paint_new                 paint_new;
    fn_paint_delete              paint_delete;
    fn_paint_set_color           paint_set_color;
    fn_paint_set_antialias       paint_set_antialias;

    fn_typeface_create_from_file typeface_create_from_file;
    fn_typeface_unref            typeface_unref;

    fn_font_new                  font_new;
    fn_font_new_with_values      font_new_with_values;
    fn_font_delete               font_delete;
    fn_font_set_size             font_set_size;
    fn_font_set_subpixel         font_set_subpixel;
    fn_font_set_edging           font_set_edging;
    fn_font_text_to_glyphs       font_text_to_glyphs;
    fn_font_get_xpos             font_get_xpos;
    fn_font_measure_text         font_measure_text;

    fn_textblob_builder_new            textblob_builder_new;
    fn_textblob_builder_delete         textblob_builder_delete;
    fn_textblob_builder_alloc_run_pos_h textblob_builder_alloc_run_pos_h;
    fn_textblob_builder_make           textblob_builder_make;
    fn_textblob_unref                  textblob_unref;

    HWND    hwnd;
    HBITMAP dib;
    void*   pixels;
    BITMAPINFO bmi;

    sk_surface_t surface;
    sk_canvas_t  canvas;
    sk_paint_t   paint;
    sk_typeface_t typeface;
    sk_font_t    font;

    int width;
    int height;
    float font_size;

    wchar_t error[512];
} ui_ctx;

static void copy_w(wchar_t* dst, size_t cap, const wchar_t* src)
{
    size_t n = src ? wcslen(src) : 0;
    if (n >= cap) n = cap - 1;
    if (n) memcpy(dst, src, n * sizeof(wchar_t));
    dst[n] = 0;
}

static void set_error(ui_ctx* c, const wchar_t* msg)
{
    if (!c) return;
    copy_w(c->error, 512, msg);
}

static void set_error_code(ui_ctx* c, const wchar_t* msg, int code)
{
    if (!c) return;
    swprintf(c->error, 512, L"%ls (GetLastError=%d)", msg, code);
}

#define LOAD(ctx, field, name) \
    do { \
        (ctx)->field = (void*)GetProcAddress((ctx)->skia, name); \
        if (!(ctx)->field) { missing = name; goto fail_missing; } \
    } while (0)

static int load_skia(ui_ctx* c)
{
    const char* missing = NULL;
    c->skia = LoadLibraryW(L"libSkiaSharp.dll");
    if (!c->skia)
    {
        set_error_code(c, L"LoadLibraryW(libSkiaSharp.dll) failed", (int)GetLastError());
        return 0;
    }

    LOAD(c, surface_new_raster_direct, "sk_surface_new_raster_direct");
    LOAD(c, surface_get_canvas, "sk_surface_get_canvas");
    LOAD(c, surface_unref, "sk_surface_unref");
    LOAD(c, canvas_clear, "sk_canvas_clear");
    LOAD(c, canvas_draw_vertices, "sk_canvas_draw_vertices");
    LOAD(c, canvas_draw_text_blob, "sk_canvas_draw_text_blob");
    LOAD(c, canvas_flush, "sk_canvas_flush");
    LOAD(c, canvas_save, "sk_canvas_save");
    LOAD(c, canvas_restore, "sk_canvas_restore");
    LOAD(c, canvas_clip_rect, "sk_canvas_clip_rect_with_operation");
    LOAD(c, vertices_make_copy, "sk_vertices_make_copy");
    LOAD(c, vertices_unref, "sk_vertices_unref");
    LOAD(c, paint_new, "sk_paint_new");
    LOAD(c, paint_delete, "sk_paint_delete");
    LOAD(c, paint_set_color, "sk_paint_set_color");
    LOAD(c, paint_set_antialias, "sk_paint_set_antialias");
    LOAD(c, typeface_create_from_file, "sk_typeface_create_from_file");
    LOAD(c, typeface_unref, "sk_typeface_unref");
    LOAD(c, font_new, "sk_font_new");
    LOAD(c, font_new_with_values, "sk_font_new_with_values");
    LOAD(c, font_delete, "sk_font_delete");
    LOAD(c, font_set_size, "sk_font_set_size");
    LOAD(c, font_set_subpixel, "sk_font_set_subpixel");
    LOAD(c, font_set_edging, "sk_font_set_edging");
    LOAD(c, font_text_to_glyphs, "sk_font_text_to_glyphs");
    LOAD(c, font_get_xpos, "sk_font_get_xpos");
    LOAD(c, font_measure_text, "sk_font_measure_text");
    LOAD(c, textblob_builder_new, "sk_textblob_builder_new");
    LOAD(c, textblob_builder_delete, "sk_textblob_builder_delete");
    LOAD(c, textblob_builder_alloc_run_pos_h, "sk_textblob_builder_alloc_run_pos_h");
    LOAD(c, textblob_builder_make, "sk_textblob_builder_make");
    LOAD(c, textblob_unref, "sk_textblob_unref");
    return 1;

fail_missing:
    {
        wchar_t buf[512];
        swprintf(buf, 512, L"libSkiaSharp.dll 缺少导出：%hs", missing);
        set_error(c, buf);
    }

    FreeLibrary(c->skia);
    c->skia = NULL;
    return 0;
}

static void destroy_resources(ui_ctx* c)
{
    if (c->surface && c->surface_unref) c->surface_unref(c->surface);
    c->surface = NULL;
    c->canvas = NULL;

    if (c->font && c->font_delete) c->font_delete(c->font);
    c->font = NULL;
    if (c->typeface && c->typeface_unref) c->typeface_unref(c->typeface);
    c->typeface = NULL;
    if (c->paint && c->paint_delete) c->paint_delete(c->paint);
    c->paint = NULL;

    if (c->dib) DeleteObject(c->dib);
    c->dib = NULL;
    c->pixels = NULL;
}

static const wchar_t* const kFontPaths[] = {
    L"C:\\Windows\\Fonts\\msyh.ttc",
    L"C:\\Windows\\Fonts\\msyhbd.ttc",
    L"C:\\Windows\\Fonts\\simhei.ttf",
    L"C:\\Windows\\Fonts\\simsun.ttc",
    L"C:\\Windows\\Fonts\\segoeui.ttf",
    L"C:\\Windows\\Fonts\\arial.ttf",
    NULL
};

// UTF-16 → UTF-8（调用方 free）
static char* utf16_to_utf8(const wchar_t* text, int* outLen)
{
    if (!text) return NULL;
    int bytes = WideCharToMultiByte(CP_UTF8, 0, text, -1, NULL, 0, NULL, NULL);
    if (bytes <= 0) return NULL;
    char* buf = (char*)malloc((size_t)bytes);
    if (!buf) return NULL;
    WideCharToMultiByte(CP_UTF8, 0, text, -1, buf, bytes, NULL, NULL);
    if (outLen) *outLen = bytes - 1;
    return buf;
}

static int create_surface(ui_ctx* c, int width, int height)
{
    HDC screen = GetDC(c->hwnd);
    if (!screen)
    {
        set_error_code(c, L"GetDC failed", (int)GetLastError());
        return 0;
    }

    ZeroMemory(&c->bmi, sizeof(c->bmi));
    c->bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    c->bmi.bmiHeader.biWidth = width;
    c->bmi.bmiHeader.biHeight = -height; // top-down：与 Skia 行序一致
    c->bmi.bmiHeader.biPlanes = 1;
    c->bmi.bmiHeader.biBitCount = 32;
    c->bmi.bmiHeader.biCompression = BI_RGB;

    c->dib = CreateDIBSection(screen, &c->bmi, DIB_RGB_COLORS, &c->pixels, NULL, 0);
    ReleaseDC(c->hwnd, screen);
    if (!c->dib || !c->pixels)
    {
        set_error_code(c, L"CreateDIBSection failed", (int)GetLastError());
        return 0;
    }

    sk_imageinfo_t info;
    ZeroMemory(&info, sizeof(info));
    info.width = width;
    info.height = height;
    info.colorType = SK_COLORTYPE_BGRA8888;
    info.alphaType = SK_ALPHATYPE_PREMUL;

    c->surface = c->surface_new_raster_direct(&info, c->pixels, (size_t)width * 4, NULL, NULL, NULL);
    if (!c->surface)
    {
        set_error(c, L"sk_surface_new_raster_direct failed");
        return 0;
    }

    c->canvas = c->surface_get_canvas(c->surface);
    if (!c->canvas)
    {
        set_error(c, L"sk_surface_get_canvas failed");
        return 0;
    }

    c->width = width;
    c->height = height;
    return 1;
}

static void create_font(ui_ctx* c)
{
    int i;
    for (i = 0; kFontPaths[i]; i++)
    {
        char path[MAX_PATH];
        WideCharToMultiByte(CP_ACP, 0, kFontPaths[i], -1, path, MAX_PATH, NULL, NULL);
        c->typeface = c->typeface_create_from_file(path, 0);
        if (c->typeface) break;
    }

    if (c->typeface)
        c->font = c->font_new_with_values(c->typeface, 15.0f, 1.0f, 0.0f);
    else
        c->font = c->font_new();

    if (c->font)
    {
        if (!c->typeface) c->font_set_size(c->font, 15.0f);
        c->font_set_subpixel(c->font, 1);
        c->font_set_edging(c->font, 1); // kAntiAlias
    }

    c->font_size = 15.0f;

    c->paint = c->paint_new();
    if (c->paint)
    {
        c->paint_set_antialias(c->paint, 1);
        c->paint_set_color(c->paint, 0xFFFFFFFF);
    }
}

static uint32_t abgr_to_argb(int v)
{
    uint32_t u = (uint32_t)v;
    uint32_t a = (u >> 24) & 0xFF;
    uint32_t b = (u >> 16) & 0xFF;
    uint32_t g = (u >> 8) & 0xFF;
    uint32_t r = u & 0xFF;
    return (a << 24) | (r << 16) | (g << 8) | b;
}

// ---------------------------------------------------------------------------
// 导出
// ---------------------------------------------------------------------------

API void* WINAPI cocoa_ui_create(HWND hwnd, int width, int height)
{
    ui_ctx* c = (ui_ctx*)calloc(1, sizeof(ui_ctx));
    if (!c) return NULL;

    c->hwnd = hwnd;
    if (!load_skia(c)) { free(c); return NULL; }
    if (!create_surface(c, width, height)) { destroy_resources(c); FreeLibrary(c->skia); free(c); return NULL; }
    create_font(c);
    return c;
}

API void WINAPI cocoa_ui_destroy(void* handle)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c) return;
    destroy_resources(c);
    if (c->skia) FreeLibrary(c->skia);
    free(c);
}

API int WINAPI cocoa_ui_resize(void* handle, int width, int height)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c) return 0;
    if (width == c->width && height == c->height) return 1;

    if (c->surface && c->surface_unref) c->surface_unref(c->surface);
    c->surface = NULL;
    c->canvas = NULL;
    if (c->dib) DeleteObject(c->dib);
    c->dib = NULL;
    c->pixels = NULL;

    return create_surface(c, width, height);
}

API void WINAPI cocoa_ui_begin(void* handle, int clearColor)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c || !c->canvas) return;
    c->canvas_clear(c->canvas, abgr_to_argb(clearColor));
}

API void WINAPI cocoa_ui_draw_vertices(void* handle,
                                       const float* xs, const float* ys,
                                       const float* us, const float* vs,
                                       const int* colors, const int* indices,
                                       int vertexCount, int indexCount)
{
    ui_ctx* c = (ui_ctx*)handle;
    (void)us; (void)vs;
    if (!c || !c->canvas || vertexCount <= 0 || indexCount <= 0) return;
    if (vertexCount > 65535 || indexCount > 65535) return;

    sk_point_t* points = (sk_point_t*)malloc((size_t)vertexCount * sizeof(sk_point_t));
    uint32_t* rgba = (uint32_t*)malloc((size_t)vertexCount * sizeof(uint32_t));
    uint16_t* idx = (uint16_t*)malloc((size_t)indexCount * sizeof(uint16_t));
    if (!points || !rgba || !idx)
    {
        free(points); free(rgba); free(idx);
        set_error(c, L"out of memory (draw_vertices)");
        return;
    }

    int i;
    for (i = 0; i < vertexCount; i++)
    {
        points[i].x = xs[i];
        points[i].y = ys[i];
        rgba[i] = colors ? abgr_to_argb(colors[i]) : 0xFFFFFFFF;
    }
    for (i = 0; i < indexCount; i++) idx[i] = (uint16_t)indices[i];

    sk_vertices_t v = c->vertices_make_copy(SK_VERTEXMODE_TRIANGLES, vertexCount, points, NULL, rgba, indexCount, idx);
    free(points); free(rgba); free(idx);
    if (!v)
    {
        set_error(c, L"sk_vertices_make_copy failed");
        return;
    }

    c->paint_set_color(c->paint, 0xFFFFFFFF);
    c->canvas_draw_vertices(c->canvas, v, SK_BLENDMODE_SRCOVER, c->paint);
    c->vertices_unref(v);
}

API void WINAPI cocoa_ui_draw_text(void* handle, float x, float y, int color, const wchar_t* text,
                                  int hasClip, float clipX0, float clipY0, float clipX1, float clipY1)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c || !c->canvas || !c->font || !text || !*text) return;

    int byteLen = 0;
    char* utf8 = utf16_to_utf8(text, &byteLen);
    if (!utf8 || byteLen <= 0) { free(utf8); return; }

    int cap = byteLen + 1;
    uint16_t* glyphs = (uint16_t*)malloc((size_t)cap * sizeof(uint16_t));
    float* xpos = (float*)malloc((size_t)cap * sizeof(float));
    if (!glyphs || !xpos)
    {
        free(utf8); free(glyphs); free(xpos);
        set_error(c, L"out of memory (draw_text)");
        return;
    }

    int count = c->font_text_to_glyphs(c->font, utf8, (size_t)byteLen, SK_TEXTENCODING_UTF8, glyphs, cap);
    if (count <= 0)
    {
        free(utf8); free(glyphs); free(xpos);
        return;
    }

    // 文本 y 为行顶：用 bounds.top（负的 ascent）换算基线。
    sk_rect_t bounds;
    c->font_measure_text(c->font, utf8, (size_t)byteLen, SK_TEXTENCODING_UTF8, &bounds, c->paint);
    float baseline = y - bounds.top;

    c->font_get_xpos(c->font, glyphs, count, xpos, x);

    sk_textblob_builder_t builder = c->textblob_builder_new();
    if (!builder)
    {
        free(utf8); free(glyphs); free(xpos);
        set_error(c, L"sk_textblob_builder_new failed");
        return;
    }

    sk_runbuffer_t rb;
    ZeroMemory(&rb, sizeof(rb));
    c->textblob_builder_alloc_run_pos_h(builder, c->font, count, baseline, NULL, &rb);
    if (rb.glyphs && rb.pos)
    {
        uint16_t* g = (uint16_t*)rb.glyphs;
        float* p = (float*)rb.pos;
        int i;
        for (i = 0; i < count; i++)
        {
            g[i] = glyphs[i];
            p[i] = xpos[i];
        }
    }

    sk_textblob_t blob = (sk_textblob_t)0;
    int clipSaved = -1;
    if (hasClip && c->canvas_save && c->canvas_clip_rect)
    {
        clipSaved = c->canvas_save(c->canvas);
        if (clipSaved >= 0)
        {
            sk_rect_t cr;
            cr.left = clipX0;
            cr.top = clipY0;
            cr.right = clipX1;
            cr.bottom = clipY1;
            // SKClipOperation_Intersect = 1；antialias = 1。
            c->canvas_clip_rect(c->canvas, &cr, 1, 1);
        }
    }

    blob = c->textblob_builder_make(builder);
    if (blob)
    {
        c->paint_set_color(c->paint, abgr_to_argb(color));
        c->canvas_draw_text_blob(c->canvas, blob, 0.0f, 0.0f, c->paint);
        c->textblob_unref(blob);
    }

    if (clipSaved >= 0 && c->canvas_restore)
    {
        c->canvas_restore(c->canvas);
    }

    c->textblob_builder_delete(builder);
    free(utf8);
    free(glyphs);
    free(xpos);
}

API void WINAPI cocoa_ui_present(void* handle)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c || !c->pixels) return;

    if (c->canvas) c->canvas_flush(c->canvas);

    HDC dc = GetDC(c->hwnd);
    if (!dc) return;
    SetDIBitsToDevice(dc, 0, 0, (DWORD)c->width, (DWORD)c->height,
                      0, 0, 0, (UINT)c->height, c->pixels, &c->bmi, DIB_RGB_COLORS);
    ReleaseDC(c->hwnd, dc);
}

API float WINAPI cocoa_ui_measure_text(void* handle, const wchar_t* text)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c || !c->font || !text) return 0.0f;

    int byteLen = 0;
    char* utf8 = utf16_to_utf8(text, &byteLen);
    if (!utf8) return 0.0f;
    float w = byteLen > 0
        ? c->font_measure_text(c->font, utf8, (size_t)byteLen, SK_TEXTENCODING_UTF8, NULL, c->paint)
        : 0.0f;
    free(utf8);
    return w;
}

API int WINAPI cocoa_ui_set_font_size(void* handle, float size)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c || !c->font || size <= 0.0f) return 0;
    c->font_set_size(c->font, size);
    c->font_size = size;
    return 1;
}

// 单段文本字号：临时切换共享字体，绘制/度量后恢复默认字号。
// fontSize <= 0 时等价于不带字号的旧接口。
API void WINAPI cocoa_ui_draw_text_sized(void* handle, float x, float y, int color, const wchar_t* text,
                                         float fontSize, int hasClip,
                                         float clipX0, float clipY0, float clipX1, float clipY1)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c || !c->font || fontSize <= 0.0f)
    {
        cocoa_ui_draw_text(handle, x, y, color, text, hasClip, clipX0, clipY0, clipX1, clipY1);
        return;
    }

    float saved = c->font_size > 0.0f ? c->font_size : 15.0f;
    if (fontSize != saved) c->font_set_size(c->font, fontSize);
    cocoa_ui_draw_text(handle, x, y, color, text, hasClip, clipX0, clipY0, clipX1, clipY1);
    if (fontSize != saved) c->font_set_size(c->font, saved);
}

API float WINAPI cocoa_ui_measure_text_sized(void* handle, const wchar_t* text, float fontSize)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!c || !c->font) return 0.0f;
    if (fontSize <= 0.0f) return cocoa_ui_measure_text(handle, text);

    float saved = c->font_size > 0.0f ? c->font_size : 15.0f;
    if (fontSize != saved) c->font_set_size(c->font, fontSize);
    float w = cocoa_ui_measure_text(handle, text);
    if (fontSize != saved) c->font_set_size(c->font, saved);
    return w;
}

API int WINAPI cocoa_ui_last_error(void* handle, wchar_t* buffer, int capacity)
{
    ui_ctx* c = (ui_ctx*)handle;
    if (!buffer || capacity <= 0) return 0;
    buffer[0] = 0;
    if (!c || !c->error[0]) return 0;
    copy_w(buffer, (size_t)capacity, c->error);
    return (int)wcslen(buffer);
}

// ---------------------------------------------------------------------------
// 顶层窗口子类化：拖动边框实时缩放时，系统进入模态 resize 循环，本进程暂停绘制；
// 顶层窗口若借用内建 BUTTON 类，会被系统画成白底按钮脸 + 居中标题 + 虚线焦点框。
// 这里用暗色填客户区，避免该默认外观（其它消息交还 DefWindowProc）。
// ---------------------------------------------------------------------------
static const wchar_t* COCOA_HOST_CLASS = L"CocoaHostWindow";

static LRESULT CALLBACK cocoa_host_wndproc(HWND hWnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    // 边框缩放：吞掉非客户区按下，避免 DefWindowProc 进入模态 sizing 循环
    // （期间主渲染循环被阻塞，控件会消失）。Co 主循环按帧 SetWindowPos 做非模态缩放。
    if (msg == WM_NCLBUTTONDOWN)
    {
        UINT hit = (UINT)wParam;
        if (hit >= HTLEFT && hit <= HTBOTTOMRIGHT)
        {
            return 0;
        }
    }

    if (msg == WM_ERASEBKGND)
    {
        HDC hdc = (HDC)wParam;
        RECT rc;
        GetClientRect(hWnd, &rc);
        HBRUSH brush = CreateSolidBrush(RGB(32, 32, 32));
        FillRect(hdc, &rc, brush);
        DeleteObject(brush);
        return 1;
    }

    if (msg == WM_PAINT)
    {
        PAINTSTRUCT ps;
        HDC hdc = BeginPaint(hWnd, &ps);
        RECT rc;
        GetClientRect(hWnd, &rc);
        HBRUSH brush = CreateSolidBrush(RGB(32, 32, 32));
        FillRect(hdc, &rc, brush);
        DeleteObject(brush);
        EndPaint(hWnd, &ps);
        return 0;
    }

    return DefWindowProcW(hWnd, msg, wParam, lParam);
}

// ---------------------------------------------------------------------------
// 通用对话框（comdlg32 / shell32）：WinForms 风格 OpenFileDialog / SaveFileDialog /
// FolderBrowserDialog / ColorDialog。结果 UTF-8 写入 Co 传入缓冲区（u8[]）。
// ---------------------------------------------------------------------------

static int wide_to_utf8_buf(const wchar_t* text, unsigned char* out, int outCap)
{
    if (!out || outCap <= 0) return 0;
    out[0] = 0;
    if (!text || !text[0]) return 0;
    int n = WideCharToMultiByte(CP_UTF8, 0, text, -1, (char*)out, outCap, NULL, NULL);
    if (n <= 0) return 0;
    return n - 1; // 不含结尾 NUL
}

// WinForms 过滤器 "Text|*.txt|All|*.*" → Win32 双 NUL 分隔（'|' 改为 '\0'）。
static void build_filter(const wchar_t* filter, wchar_t* out, int cap)
{
    if (!out || cap <= 0) return;
    out[0] = 0;
    out[1] = 0;
    if (!filter) return;
    int i = 0;
    while (filter[i] && i < cap - 2)
    {
        out[i] = (filter[i] == L'|') ? L'\0' : filter[i];
        i++;
    }
    out[i] = 0;
    out[i + 1] = 0;
}

API int WINAPI cocoa_ui_open_file(const wchar_t* title, const wchar_t* filter,
                                  const wchar_t* initialDir, const wchar_t* fileName,
                                  unsigned char* outUtf8, int outCap)
{
    if (outUtf8 && outCap > 0) outUtf8[0] = 0;
    OPENFILENAMEW ofn;
    ZeroMemory(&ofn, sizeof(ofn));
    wchar_t fileBuf[1024];
    fileBuf[0] = 0;
    if (fileName && fileName[0]) copy_w(fileBuf, 1024, fileName);
    wchar_t filterBuf[2048];
    build_filter(filter, filterBuf, 2048);
    ofn.lStructSize = sizeof(ofn);
    ofn.hwndOwner = GetActiveWindow();
    ofn.lpstrFilter = filterBuf;
    ofn.lpstrFile = fileBuf;
    ofn.nMaxFile = 1024;
    ofn.lpstrTitle = (title && title[0]) ? title : NULL;
    ofn.lpstrInitialDir = (initialDir && initialDir[0]) ? initialDir : NULL;
    ofn.Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;
    if (!GetOpenFileNameW(&ofn)) return 0;
    return wide_to_utf8_buf(fileBuf, outUtf8, outCap);
}

API int WINAPI cocoa_ui_save_file(const wchar_t* title, const wchar_t* filter,
                                  const wchar_t* initialDir, const wchar_t* fileName,
                                  const wchar_t* defaultExt,
                                  unsigned char* outUtf8, int outCap)
{
    if (outUtf8 && outCap > 0) outUtf8[0] = 0;
    OPENFILENAMEW ofn;
    ZeroMemory(&ofn, sizeof(ofn));
    wchar_t fileBuf[1024];
    fileBuf[0] = 0;
    if (fileName && fileName[0]) copy_w(fileBuf, 1024, fileName);
    wchar_t filterBuf[2048];
    build_filter(filter, filterBuf, 2048);
    ofn.lStructSize = sizeof(ofn);
    ofn.hwndOwner = GetActiveWindow();
    ofn.lpstrFilter = filterBuf;
    ofn.lpstrFile = fileBuf;
    ofn.nMaxFile = 1024;
    ofn.lpstrTitle = (title && title[0]) ? title : NULL;
    ofn.lpstrInitialDir = (initialDir && initialDir[0]) ? initialDir : NULL;
    ofn.lpstrDefExt = (defaultExt && defaultExt[0]) ? defaultExt : NULL;
    ofn.Flags = OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;
    if (!GetSaveFileNameW(&ofn)) return 0;
    return wide_to_utf8_buf(fileBuf, outUtf8, outCap);
}

API int WINAPI cocoa_ui_pick_folder(const wchar_t* title, const wchar_t* initialDir,
                                    unsigned char* outUtf8, int outCap)
{
    if (outUtf8 && outCap > 0) outUtf8[0] = 0;
    BROWSEINFOW bi;
    ZeroMemory(&bi, sizeof(bi));
    bi.hwndOwner = GetActiveWindow();
    bi.lpszTitle = (title && title[0]) ? title : L"Select Folder";
    bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE | BIF_EDITBOX;
    if (initialDir && initialDir[0])
    {
        // BROWSEINFO 无直接初始目录字段；通过回调/额外接口较复杂，忽略初始目录。
    }
    PIDLIST_ABSOLUTE pidl = SHBrowseForFolderW(&bi);
    if (!pidl) return 0;
    wchar_t path[MAX_PATH];
    path[0] = 0;
    BOOL ok = SHGetPathFromIDListW(pidl, path);
    CoTaskMemFree(pidl);
    if (!ok) return 0;
    return wide_to_utf8_buf(path, outUtf8, outCap);
}

API int WINAPI cocoa_ui_pick_color(int initialAbgr, int* outAbgr)
{
    if (outAbgr) *outAbgr = 0;
    static COLORREF custom[16];
    CHOOSECOLORW cc;
    ZeroMemory(&cc, sizeof(cc));
    cc.lStructSize = sizeof(cc);
    cc.hwndOwner = GetActiveWindow();
    cc.rgbResult = (COLORREF)(initialAbgr & 0x00FFFFFF);
    cc.lpCustColors = custom;
    cc.Flags = CC_FULLOPEN | CC_RGBINIT | CC_ANYCOLOR;
    if (!ChooseColorW(&cc)) return 0;
    if (outAbgr) *outAbgr = (int)(0xFF000000u | (uint32_t)(cc.rgbResult & 0x00FFFFFF));
    return 1;
}

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH)
    {
        // 注册自建顶层窗口类：正常非客户区（标题栏/最小化/最大化/关闭），
        // WM_PAINT/WM_ERASEBKGND 由 cocoa_host_wndproc 填暗色（模态缩放期间也保持深色）。
        WNDCLASSEXW wc;
        ZeroMemory(&wc, sizeof(wc));
        wc.cbSize = sizeof(wc);
        wc.style = CS_HREDRAW | CS_VREDRAW;
        wc.lpfnWndProc = cocoa_host_wndproc;
        wc.hInstance = inst;
        wc.hCursor = LoadCursorW(NULL, (LPCWSTR)IDC_ARROW);
        wc.hbrBackground = CreateSolidBrush(RGB(32, 32, 32));
        wc.lpszClassName = COCOA_HOST_CLASS;
        RegisterClassExW(&wc);
    }

    return TRUE;
}

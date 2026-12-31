using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Components;

namespace Web.Shared;

/// <summary>
/// 24/12/2026: tostadora Royal animada (Stock de café → Crudo). 31/12: una por lugar (FRIKAF, CARTUJANO, ARIEL…), con el nombre en el tambor; apagada si no hay café.
/// La bolsa (con el tono de ese crudo) vuelca granos verdes, el tambor los dora y salen a la bandeja.
/// La página que la usa pone UNA vez <see cref="Base"/> (estilos y degradés) y un <see cref="Svg"/> por tostadora.
/// </summary>
public static class CafeRoyal
{
    public static readonly MarkupString Base = new("""
        <style>
        .ry { display:block; width:100%; height:auto; background:linear-gradient(#fbf4ea, #f1e4d3); }
        .ry-gira { animation:rygira 3s linear infinite; transform-box:fill-box; transform-origin:center; }
        .ry-brazo { animation:rygira 5s linear infinite; }
        @keyframes rygira { to { transform:rotate(360deg); } }
        .ry-junta { animation:ryjunta 2.4s linear infinite; }
        @keyframes ryjunta { from { transform:translateY(-24px); } to { transform:translateY(0); } }
        .ry-verde { animation:rycae .9s linear infinite; }
        @keyframes rycae { from { transform:translateY(0); opacity:1; } 85% { opacity:1; } to { transform:translateY(30px); opacity:0; } }
        .ry-sale { animation:rysale 1.1s linear infinite; }
        @keyframes rysale { to { transform:translate(26px, 26px); } }
        .ry-tuesta { animation:rytuesta 9s ease-in-out infinite; fill:#b07a3c; }
        @keyframes rytuesta { 0%, 8% { fill:#93a05c; } 45% { fill:#b07a3c; } 80%, 100% { fill:#55301c; } }
        .ry-fuego { animation:ryfuego .5s ease-in-out infinite alternate; transform-box:fill-box; transform-origin:50% 100%; }
        @keyframes ryfuego { from { transform:scaleY(.75); } to { transform:scaleY(1.12); } }
        .ry-humo { animation:ryhumo 3.4s ease-out infinite; opacity:0; }
        @keyframes ryhumo { 0% { opacity:0; transform:translate(0, 0); } 25% { opacity:.75; } 100% { opacity:0; transform:translate(14px, -34px); } }
        .ry-bolsa { animation:rymece 1.8s ease-in-out infinite alternate; transform-box:fill-box; transform-origin:center; }
        @keyframes rymece { from { transform:rotate(-3deg); } to { transform:rotate(3deg); } }
        .ry-off * { animation:none !important; } .ry-off .ry-fuego, .ry-off .ry-humo, .ry-off .ry-verde, .ry-off .ry-sale, .ry-off .ry-bolsa, .ry-off .ry-gira ellipse, .ry-off path.ry-tuesta { display:none; }
        @media (prefers-reduced-motion: reduce) { .ry * { animation:none !important; } .ry-humo { opacity:.4; } }
        </style>
        <svg width="0" height="0" style="position:absolute" aria-hidden="true"><defs>
        <linearGradient id="ryac" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#6d6a68"/><stop offset=".28" stop-color="#b9b3ac"/><stop offset=".6" stop-color="#77716c"/><stop offset="1" stop-color="#383432"/></linearGradient>
        <linearGradient id="ryhi" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#3c3a3b"/><stop offset="1" stop-color="#1f1d1e"/></linearGradient>
        <pattern id="rygr" width="14" height="10" patternUnits="userSpaceOnUse"><rect width="14" height="10" fill="#5b3420"/><ellipse cx="4" cy="3" rx="3.2" ry="2.2" fill="#7a4a2e"/><ellipse cx="11" cy="7.5" rx="3.2" ry="2.2" fill="#87553a"/></pattern>
        <clipPath id="rytam"><rect x="96" y="66" width="142" height="76"/></clipPath><clipPath id="ryvis"><rect x="112" y="98" width="86" height="32" rx="16"/></clipPath>
        </defs></svg>
        """);

    public static MarkupString Svg(string lugar, string tela, string borde, bool prendida = true)
    {
        var letra = Math.Min(19, 118 / (Math.Max(lugar.Length, 1) * .95));   // que entre en el tambor
        var bandeja = prendida ? "url(#rygr)" : "#6b6560";
        var s = new StringBuilder();
        void P(FormattableString t) => s.Append(t.ToString(CultureInfo.InvariantCulture));
        P($"<svg class=\"ry{(prendida ? "" : " ry-off")}\" viewBox=\"20 -66 370 270\" role=\"img\" aria-label=\"Tostadora {WebUtility.HtmlEncode(lugar)}, {(prendida ? "tostando" : "apagada")}\"><rect x=\"20\" y=\"188\" width=\"370\" height=\"16\" fill=\"#e3d2bd\"/>");
        // chimenea y humo
        P($"<rect x=\"205\" y=\"-22\" width=\"16\" height=\"90\" fill=\"#5c5855\"/><rect x=\"201\" y=\"-26\" width=\"24\" height=\"7\" rx=\"2\" fill=\"#3c3a3b\"/>");
        for (var i = 0; i < 3; i++) P($"<circle class=\"ry-humo\" style=\"animation-delay:{i * 1.1:0.##}s\" cx=\"213\" cy=\"-30\" r=\"{7 + i * 2}\" fill=\"#cbbfb3\"/>");
        // base con el fuego
        P($"<path d=\"M98 146H246V188H232V178H112V188H98Z\" fill=\"url(#ryhi)\"/><rect x=\"118\" y=\"149\" width=\"106\" height=\"24\" rx=\"4\" fill=\"#120c0a\"/>");
        for (var i = 0; i < 7; i++)
        {
            var x = i * 14;
            P($"<path class=\"ry-fuego\" style=\"animation-delay:-{i * .17:0.##}s\" d=\"M{123 + x} 172Q{121 + x} 162 {129 + x} 152Q{137 + x} 163 {134 + x} 172Z\" fill=\"{(i % 2 == 1 ? "#ffb13d" : "#f2662b")}\"/>");
        }
        // tambor (las juntas que bajan lo hacen girar) con la mirilla
        P($"<rect x=\"96\" y=\"66\" width=\"142\" height=\"76\" fill=\"url(#ryac)\"/><g clip-path=\"url(#rytam)\"><g class=\"ry-junta\">");
        for (var i = 0; i < 5; i++) P($"<path d=\"M96 {66 + i * 24}H238\" stroke=\"#2b2826\" stroke-opacity=\".45\" stroke-width=\"2\"/>");
        P($"</g></g><text x=\"170\" y=\"88\" text-anchor=\"middle\" font-family=\"Georgia,serif\" font-weight=\"700\" font-size=\"{letra:0.#}\" letter-spacing=\"{letra * .13:0.#}\" fill=\"#f4d98f\" stroke=\"#2b2420\" stroke-width=\"3\" paint-order=\"stroke\">{WebUtility.HtmlEncode(lugar.ToUpperInvariant())}</text>");
        P($"<rect x=\"112\" y=\"98\" width=\"86\" height=\"32\" rx=\"16\" fill=\"#1a1210\" stroke=\"#c9a14a\" stroke-width=\"3\"/><g clip-path=\"url(#ryvis)\"><path class=\"ry-tuesta\" d=\"M110 121Q140 111 200 119V132H110Z\"/>");
        for (var i = 0; i < 9; i++)
            P($"<g class=\"ry-gira\" style=\"animation-duration:{1.3 + i % 3 * .3:0.##}s;animation-delay:-{i * .31:0.##}s\"><rect x=\"{110 + i * 8.5:0.##}\" y=\"102\" width=\"22\" height=\"22\" fill=\"none\"/><ellipse class=\"ry-tuesta\" cx=\"{114 + i * 8.5:0.##}\" cy=\"113\" rx=\"4.6\" ry=\"3.1\"/></g>");
        // volante, frente y boca de salida
        P($"</g><g stroke=\"#2b2826\" fill=\"none\"><circle cx=\"78\" cy=\"106\" r=\"31\" stroke-width=\"7\"/><g class=\"ry-gira\"><circle cx=\"78\" cy=\"106\" r=\"28\" stroke=\"none\"/><path d=\"M78 78V134M50 106H106M58 86L98 126M98 86L58 126\" stroke-width=\"3.5\"/></g></g><circle cx=\"78\" cy=\"106\" r=\"7\" fill=\"#c9a14a\"/><path d=\"M72 137L66 188M84 137L90 188\" stroke=\"#2b2826\" stroke-width=\"5\"/>");
        P($"<path d=\"M236 58H254V152H236Z\" fill=\"#2b2829\"/><path d=\"M254 88H264Q270 100 264 112H254Z\" fill=\"#c9a14a\"/><circle cx=\"245\" cy=\"68\" r=\"3\" fill=\"#c9a14a\"/><circle cx=\"245\" cy=\"142\" r=\"3\" fill=\"#c9a14a\"/><path d=\"M254 118L284 134L280 142L254 132Z\" fill=\"#6b6560\"/>");
        // embudo, granos verdes y la bolsa volcando
        P($"<path d=\"M126 22H176L162 50V66H140V50Z\" fill=\"#8a837d\" stroke=\"#3c3a3b\" stroke-width=\"2.5\"/>");
        for (var i = 0; i < 8; i++) P($"<ellipse class=\"ry-verde\" style=\"animation-delay:-{i * .115:0.###}s\" cx=\"{145 + i % 4 * 4}\" cy=\"{-4 + i % 2 * 3}\" rx=\"3.6\" ry=\"2.5\" fill=\"#8f9d58\"/>");
        P($"<g class=\"ry-bolsa\"><g transform=\"translate(110 -10) rotate(118) scale(.58) translate(-60 -70)\"><path d=\"M23 21Q15 8 8 13Q6 23 17 31Q8 76 14 123Q16 133 29 132Q60 137 91 132Q104 133 106 123Q112 76 103 31Q114 23 112 13Q105 8 97 21Q60 28 23 21Z\" fill=\"{tela}\" stroke=\"{borde}\" stroke-width=\"3\"/><path d=\"M19 30Q60 38 101 30\" fill=\"none\" stroke=\"#f7ecd5\" stroke-width=\"3\" stroke-dasharray=\"6 4\"/><g transform=\"translate(60 84) scale(1.7)\" fill=\"{borde}\"><ellipse cx=\"-8\" rx=\"6\" ry=\"9\" transform=\"rotate(-25 -8 0)\"/><ellipse cx=\"8\" rx=\"6\" ry=\"9\" transform=\"rotate(25 8 0)\"/></g></g></g>");
        // bandeja de enfriado
        P($"<path d=\"M288 160L282 188M352 160L358 188\" stroke=\"#2b2826\" stroke-width=\"5\"/><path d=\"M262 148V158Q262 176 320 176T378 158V148Z\" fill=\"#4b4745\"/><ellipse cx=\"320\" cy=\"148\" rx=\"58\" ry=\"17\" fill=\"#8a837d\"/><ellipse cx=\"320\" cy=\"147\" rx=\"52\" ry=\"13.5\" fill=\"{bandeja}\"/><g transform=\"translate(320 147) scale(1 .26)\"><g class=\"ry-brazo\"><path d=\"M-49 0H49M0 -49V49\" stroke=\"#d8d1c8\" stroke-width=\"6\"/></g></g><ellipse cx=\"320\" cy=\"145\" rx=\"6\" ry=\"4\" fill=\"#c9a14a\"/>");
        for (var i = 0; i < 6; i++) P($"<ellipse class=\"ry-sale\" style=\"animation-delay:-{i * .18:0.##}s\" cx=\"{268 + i % 2 * 4}\" cy=\"{122 - i % 3 * 2}\" rx=\"3.6\" ry=\"2.5\" fill=\"#5b3420\"/>");
        return new MarkupString(s.Append("</svg>").ToString());
    }
}

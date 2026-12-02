using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Api.Services;

/// <summary>
/// Job que cada 30 minutos:
///   1. Sincroniza ordenes nuevas de MeLi (últimas 6h por safety).
///   2. Descuenta stock de las que llegaron con MeliItemComponente.
///
/// Pensado para el modo "shadow" — el usuario NO tiene que apretar nada manual.
/// Si MeLi tira un error temporal, el job sigue tratando cada 30 min.
/// </summary>
public class MeliAutoSyncBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MeliAutoSyncBackgroundService> _logger;
    private static readonly TimeSpan Period = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(2); // esperar a que arranque la app

    public MeliAutoSyncBackgroundService(IServiceScopeFactory scopeFactory, ILogger<MeliAutoSyncBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(FirstDelay, stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var orderSvc = scope.ServiceProvider.GetRequiredService<MeliOrderService>();
                var stockSvc = scope.ServiceProvider.GetRequiredService<MeliStockSyncService>();

                var to = DateTime.UtcNow;
                var from = to.AddHours(-6); // ventana generosa por safety
                _logger.LogInformation("[MeLi auto-sync] Trayendo ordenes desde {From}...", from);
                var syncResult = await orderSvc.SyncOrdersAsync(from, to);
                _logger.LogInformation("[MeLi auto-sync] Sincronizadas {N} ordenes ({E} errores)",
                    syncResult.TotalSynced, syncResult.TotalErrors);

                // 2026-06-15: re-chequear órdenes pendientes (ready_to_print, etc) para que el
                // cálculo de stock reservado refleje la realidad. Sin esto las órdenes viejas
                // quedan congeladas y la reserva aparece sobre-estimada.
                try
                {
                    var refrescadas = await orderSvc.RefreshPendingOrdersAsync(dias: 7);
                    if (refrescadas > 0)
                        _logger.LogInformation("[MeLi auto-sync] Refrescadas {N} ordenes pendientes (estado pre-despacho)", refrescadas);
                }
                catch (Exception ex2)
                {
                    _logger.LogWarning(ex2, "[MeLi auto-sync] Error al refrescar ordenes pendientes (no critico)");
                }

                // 2026-07-27: refrescar el estado de ENTREGA de los envíos Flex/ME1 pendientes,
                // así el check "Entregado" del Mapeo se actualiza solo (antes quedaba viejo).
                try
                {
                    var shipmentSvc = scope.ServiceProvider.GetRequiredService<MeliShipmentService>();
                    var envUpdated = await shipmentSvc.RefreshPendingShipmentStatusesAsync();
                    if (envUpdated > 0)
                        _logger.LogInformation("[MeLi auto-sync] Refrescados {N} envíos Flex/ME1 (estado de entrega)", envUpdated);
                }
                catch (Exception ex3)
                {
                    _logger.LogWarning(ex3, "[MeLi auto-sync] Error refrescando estados de envíos (no critico)");
                }

                var stockResult = await stockSvc.ProcessPendingAsync(maxBatch: 500);
                if (stockResult.Procesadas > 0)
                {
                    _logger.LogInformation("[MeLi auto-sync] Stock: {P} ordenes procesadas (cafe={C}, otros={O}, sin link={S})",
                        stockResult.Procesadas, stockResult.DescontadasCafe, stockResult.DescontadasOtros, stockResult.SinLinkear);
                }

                // 2026-12-02: respaldo por si se perdió el aviso de MeLi de una cancelación.
                try { await stockSvc.ReponerCanceladasAsync(stoppingToken); }
                catch (Exception ex4) { _logger.LogWarning(ex4, "[MeLi auto-sync] Error devolviendo stock de canceladas (no critico)"); }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[MeLi auto-sync] Error en el job");
            }

            try { await Task.Delay(Period, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}

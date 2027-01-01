// v0.13.4: route map for fleet screens (Today mini map, full-screen map, My days). Dark map, the route driven, numbered donor
// pins (green = done, blue = next, grey = later) and the van with its heading. Built on Leaflet inside a web view and updated
// in place (no reload), so it does not flicker when the day refreshes.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:convert';
import 'package:flutter/material.dart' hide Text;
import 'package:webview_flutter/webview_flutter.dart';
import 't.dart';
import 'theme.dart';
import 'office_layer.dart';
import '../api.dart';

const _html = r'''<!DOCTYPE html><html><head><meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
<link rel="stylesheet" href="https://cdnjs.cloudflare.com/ajax/libs/leaflet/1.9.4/leaflet.min.css">
<script src="https://cdnjs.cloudflare.com/ajax/libs/leaflet/1.9.4/leaflet.min.js"></script>
<link rel="stylesheet" href="https://cdn.jsdelivr.net/npm/maplibre-gl@5.24.2/dist/maplibre-gl.css">
<script src="https://cdn.jsdelivr.net/npm/maplibre-gl@5.24.2/dist/maplibre-gl.js"></script>
<script src="https://cdn.jsdelivr.net/npm/@maplibre/maplibre-gl-leaflet@0.1.4/leaflet-maplibre-gl.js"></script>
<style>html,body,#m{margin:0;height:100%;background:#e8eef3}
.ofc{position:absolute;transform:translate(-50%,-50%);white-space:nowrap;font:700 11px system-ui;color:#1e1b4b;background:#fff;border:2px solid #4f46e5;border-radius:9px;padding:4px 7px;box-shadow:0 3px 8px rgba(0,0,0,.3)}
.dk{filter:invert(1) hue-rotate(180deg) brightness(.92) contrast(.92) saturate(.55)}
.pin{width:24px;height:24px;border-radius:50%;display:grid;place-items:center;font:700 12px -apple-system,sans-serif;color:#fff;border:2px solid #fff;transform:translate(-50%,-50%);box-shadow:0 0 10px rgba(0,0,0,.5)}
.van{position:relative;transform:translate(-50%,-50%)}.van .p{position:absolute;left:50%;top:50%;width:46px;height:46px;margin:-23px 0 0 -23px;border-radius:50%;background:#3b82f6;opacity:.35;animation:p 2s infinite}
.van .c{position:relative;width:26px;height:26px;border-radius:50%;background:#0f172a;border:2px solid #60a5fa;display:grid;place-items:center;box-shadow:0 0 14px #3b82f6}
@keyframes p{0%{transform:scale(.4);opacity:.6}100%{transform:scale(1.4);opacity:0}}
.leaflet-control-attribution{background:rgba(15,23,42,.6)!important;color:#64748b!important;font-size:9px}.leaflet-control-attribution a{color:#94a3b8!important}</style></head>
<body><div id="m"></div><script>
var map=L.map('m',{zoomControl:false,attributionControl:true}).setView([25.2321,55.5612],11);
(function(){var osm=function(){L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png',{maxZoom:19,attribution:'© OpenStreetMap'}).addTo(map)};
 if(!(window.maplibregl&&L.maplibreGL))return osm();
 try{var gl=L.maplibreGL({style:'https://tiles.openfreemap.org/styles/liberty',attribution:'© OpenFreeMap © OpenStreetMap'}).addTo(map),m=gl.getMaplibreMap();
  var en=function(){(m.getStyle().layers||[]).forEach(function(l){if(l.type!=='symbol')return;var tf=m.getLayoutProperty(l.id,'text-field');
   if(tf!=null&&JSON.stringify(tf).indexOf('name')>=0)m.setLayoutProperty(l.id,'text-field',['coalesce',['get','name:en'],['get','name_en'],['get','name']]);});};
  m.on('style.load',en);}catch(e){osm();}})();
var layer=L.layerGroup().addTo(map),fitted=false,office=null;
function setData(d){layer.clearLayers();var pts=[];
 if(d.office&&!office){office=L.layerGroup().addTo(map);L.circle([d.office.lat,d.office.lng],{radius:d.office.r||500,color:'#818cf8',weight:1.5,dashArray:'5 6',fillColor:'#6366f1',fillOpacity:.08,interactive:false}).addTo(office);
  L.marker([d.office.lat,d.office.lng],{icon:L.divIcon({className:'',iconSize:[0,0],html:'<div class="ofc">🏢 Tarahum office</div>'})}).addTo(office);}
 if(d.route&&d.route.length>1){var ll=d.route.map(function(p){return[p.lat,p.lng]});L.polyline(ll,{color:'#22d3ee',weight:4,opacity:.85}).addTo(layer);L.polyline(ll,{color:'#22d3ee',weight:12,opacity:.15}).addTo(layer);pts=pts.concat(ll);}
 (d.stops||[]).forEach(function(s){if(s.lat==null)return;var c=s.state=='done'?'#16a34a':s.state=='next'?'#2563eb':'#475569';
  L.marker([s.lat,s.lng],{icon:L.divIcon({className:'',iconSize:[0,0],html:'<div class="pin" style="background:'+c+'">'+s.n+'</div>'})}).addTo(layer);pts.push([s.lat,s.lng]);});
 if(d.van){var h=d.van.heading;L.marker([d.van.lat,d.van.lng],{icon:L.divIcon({className:'',iconSize:[0,0],html:'<div class="van"><div class="p"></div><div class="c">'+(h!=null?'<svg viewBox="0 0 24 24" width="18" height="18" style="transform:rotate('+h+'deg)"><path d="M12 3l6 16-6-3-6 3z" fill="#60a5fa"/></svg>':'')+'</div></div>'})}).addTo(layer);pts.push([d.van.lat,d.van.lng]);}
 if(!fitted&&pts.length){map.fitBounds(pts,{padding:[30,30],maxZoom:15});fitted=true;}}
</script></body></html>''';

/// The route map. [data] = {route: [{lat,lng}], stops: [{n, lat, lng, state: done|next|later}], van: {lat,lng,heading}}.
class FleetRouteMap extends StatefulWidget {
  final Map<String, dynamic> data;
  final double height;
  final VoidCallback? onTap;
  const FleetRouteMap({super.key, required this.data, this.height = 220, this.onTap});

  /// Map data from a working day as the server sends it (route, jobs, last position, live heading).
  static Map<String, dynamic> fromDay(Map<String, dynamic> d) {
    final jobs = (d['jobs'] as List? ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final nextId = (d['live'] as Map?)?['next']?['id'] ?? (d['current'] as Map?)?['id'];
    var n = 0;
    return {
      'route': (d['route'] as List? ?? const []).map((p) => {'lat': p['lat'], 'lng': p['lng']}).toList(),
      'stops': [
        for (final j in jobs)
          {
            'n': ++n, 'lat': j['lat'], 'lng': j['lng'],
            'state': !const {'Pending', 'Arrived', 'Loading'}.contains(j['status']) ? 'done' : j['id'] == nextId ? 'next' : 'later',
          }
      ],
      if (d['officeLat'] is num) 'office': {'lat': d['officeLat'], 'lng': d['officeLng'], 'r': Office.where.value?.$2 ?? 500}
      else if (Office.where.value != null) 'office': {'lat': Office.where.value!.$1.latitude, 'lng': Office.where.value!.$1.longitude, 'r': Office.where.value!.$2},
      if (d['last'] is Map && d['status'] == 'Active')
        'van': {'lat': d['last']['lat'], 'lng': d['last']['lng'], 'heading': (d['live'] as Map?)?['heading']},
    };
  }

  @override
  State<FleetRouteMap> createState() => _FleetRouteMapState();
}

class _FleetRouteMapState extends State<FleetRouteMap> {
  final _c = WebViewController();
  bool _ready = false;

  @override
  void initState() {
    super.initState();
    Office.load().then((_) { if (_ready) _push(); });
    _c
      ..setJavaScriptMode(JavaScriptMode.unrestricted)
      ..setBackgroundColor(const Color(0xFF0B1220))
      ..setNavigationDelegate(NavigationDelegate(onPageFinished: (_) { _ready = true; _push(); }))
      ..loadHtmlString(_html, baseUrl: '${Api.permanentUrl}/');
  }

  @override
  void didUpdateWidget(covariant FleetRouteMap old) {
    super.didUpdateWidget(old);
    _push();
  }

  void _push() {
    if (!_ready) return;
    _c.runJavaScript('setData(${jsonEncode(widget.data)})');
  }

  @override
  Widget build(BuildContext context) => ClipRRect(
        borderRadius: BorderRadius.circular(16),
        child: SizedBox(
          height: widget.height,
          child: Stack(children: [
            WebViewWidget(controller: _c),
            if (widget.onTap != null)
              Positioned.fill(child: GestureDetector(behavior: HitTestBehavior.translucent, onTap: widget.onTap)),
            if (widget.onTap != null)
              PositionedDirectional(end: 8, top: 8, child: Container(
                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
                decoration: BoxDecoration(color: Colors.black54, borderRadius: BorderRadius.circular(10)),
                child: const Row(mainAxisSize: MainAxisSize.min, children: [
                  Icon(Icons.open_in_full, size: 14, color: Colors.white), SizedBox(width: 4),
                  Text('Full map', style: TextStyle(color: Colors.white, fontSize: 11.5, fontWeight: FontWeight.w700)),
                ]),
              )),
          ]),
        ),
      );
}

/// Full-screen map of a working day.
class FleetMapPage extends StatelessWidget {
  final Map<String, dynamic> data;
  final String title;
  const FleetMapPage({super.key, required this.data, this.title = 'Route'});
  @override
  Widget build(BuildContext context) => Scaffold(
        backgroundColor: const Color(0xFF0B1220),
        appBar: AppBar(title: Text(title)),
        body: Padding(padding: const EdgeInsets.all(8), child: FleetRouteMap(data: data, height: MediaQuery.of(context).size.height)),
      );
}

/// Small figure tile used on Today and My days.
class FleetStat extends StatelessWidget {
  final String value, label;
  final IconData icon;
  final Color color;
  const FleetStat(this.icon, this.value, this.label, {super.key, this.color = Brand.primary});
  @override
  Widget build(BuildContext context) => Container(
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(14), border: Border.all(color: Brand.line)),
        child: Row(children: [
          Icon(icon, color: color, size: 20),
          const SizedBox(width: 8),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(value, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16), overflow: TextOverflow.ellipsis),
            Text(label, style: const TextStyle(color: Brand.ink2, fontSize: 11.5), overflow: TextOverflow.ellipsis),
          ])),
        ]),
      );
}

// v0.15: drives the phone noticed in working hours with no trip recorded - add as a missed trip or mark personal.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import 'package:intl/intl.dart';
import '../drive_detector.dart';
import '../i18n.dart';
import 'missed_trip_page.dart';
import 't.dart';
import 'theme.dart';

class DetectedDrivesCard extends StatelessWidget {
  const DetectedDrivesCard({super.key});
  @override
  Widget build(BuildContext context) => AnimatedBuilder(
        animation: DriveDetector.I,
        builder: (context, _) {
          final list = DriveDetector.I.pending;
          if (list.isEmpty) return const SizedBox.shrink();
          final f = DateFormat('EEE d MMM, HH:mm');
          return Padding(
            padding: const EdgeInsets.only(bottom: 14),
            child: Panel(
              padding: const EdgeInsets.all(16),
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                const Row(children: [
                  Icon(Icons.directions_car_outlined, color: Brand.warn), SizedBox(width: 8),
                  Expanded(child: Text('Drives with no trip recorded', style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
                ]),
                const SizedBox(height: 4),
                const Text('Your phone noticed these drives in working hours. Only the times are kept, on this phone.', style: TextStyle(color: Brand.ink2, fontSize: 12.5)),
                for (final d in list) ...[
                  const Divider(height: 20),
                  Text('${f.format(DateTime.parse('${d['from']}').toLocal())} - ${DateFormat('HH:mm').format(DateTime.parse('${d['to']}').toLocal())}',
                      style: const TextStyle(fontWeight: FontWeight.w700)),
                  const SizedBox(height: 8),
                  Row(children: [
                    Expanded(child: FilledButton(onPressed: () async {
                      await Navigator.push(context, MaterialPageRoute(builder: (_) => MissedTripPage(
                          from: DateTime.parse('${d['from']}'), to: DateTime.parse('${d['to']}'))));
                      await DriveDetector.I.answer(d);
                    }, child: Text(tr('Tarahum work: add it')))),
                    const SizedBox(width: 8),
                    Expanded(child: OutlinedButton(onPressed: () => DriveDetector.I.answer(d), child: Text(tr('It was personal')))),
                  ]),
                ],
              ]),
            ),
          );
        },
      );
}

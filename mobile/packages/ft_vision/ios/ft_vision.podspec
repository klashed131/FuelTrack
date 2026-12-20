Pod::Spec.new do |s|
  s.name             = 'ft_vision'
  s.version          = '0.1.0'
  s.summary          = 'Apple Vision text recognition for FuelTrack'
  s.description      = 'On-device OCR for odometers and fuel receipts.'
  s.homepage         = 'https://tarahum.ae'
  s.license          = { :type => 'Proprietary', :text => 'Copyright Faraz Moula. All rights reserved.' }
  s.author           = { 'Faraz Moula' => 'faraz@tarahum.ae' }
  s.source           = { :path => '.' }
  s.source_files     = 'Classes/**/*'
  s.resources        = ['Resources/*.mlmodelc']
  s.dependency 'Flutter'
  s.platform         = :ios, '14.0'
  s.frameworks       = 'Vision', 'VisionKit', 'AVFoundation', 'CoreML'
  s.swift_version    = '5.0'
  s.pod_target_xcconfig = { 'DEFINES_MODULE' => 'YES' }
end

// MdnsDiscovery.swift
// Ecosys iOS App
// mDNS peer discovery and advertising using Network.framework NWBrowser / NWListener.

import Foundation
import Network

final class MdnsDiscovery: NSObject {

    // MARK: - Callbacks

    /// Called when a peer is discovered: (deviceName, host, port)
    var onPeerFound: ((String, String, Int) -> Void)?
    /// Called when a previously discovered peer is removed.
    var onPeerLost: ((String) -> Void)?

    // MARK: - Private state

    private var browser: NWBrowser?
    private var listener: NWListener?
    private let queue = DispatchQueue(label: "com.ecosys.mdns", qos: .utility)

    private static let serviceType = "_ecosys._tcp"
    private static let domain = "local."

    // MARK: - Browsing

    func startBrowsing() {
        let descriptor = NWBrowser.Descriptor.bonjour(type: Self.serviceType, domain: Self.domain)
        let parameters = NWParameters()
        parameters.includePeerToPeer = true

        let browser = NWBrowser(for: descriptor, using: parameters)
        self.browser = browser

        browser.stateUpdateHandler = { [weak self] state in
            switch state {
            case .ready:
                break
            case .failed(let error):
                print("[MdnsDiscovery] Browser failed: \(error)")
                self?.restartBrowsing(after: 5)
            default:
                break
            }
        }

        browser.browseResultsChangedHandler = { [weak self] results, changes in
            guard let self else { return }
            for change in changes {
                switch change {
                case .added(let result):
                    self.resolve(result: result)
                case .removed(let result):
                    if case .service(let name, _, _, _) = result.endpoint {
                        self.onPeerLost?(name)
                    }
                default:
                    break
                }
            }
        }

        browser.start(queue: queue)
    }

    private func restartBrowsing(after seconds: TimeInterval) {
        queue.asyncAfter(deadline: .now() + seconds) { [weak self] in
            self?.startBrowsing()
        }
    }

    // MARK: - Resolve service → host + port

    private func resolve(result: NWBrowser.Result) {
        guard case .service(let name, _, _, _) = result.endpoint else { return }

        let params = NWParameters.tcp
        params.includePeerToPeer = true

        let connection = NWConnection(to: result.endpoint, using: params)
        connection.stateUpdateHandler = { [weak self] state in
            switch state {
            case .ready:
                // Extract host and port from the resolved path
                if let innerEndpoint = connection.currentPath?.remoteEndpoint,
                   case .hostPort(let host, let port) = innerEndpoint {
                    let hostStr: String
                    switch host {
                    case .ipv4(let v4):  hostStr = "\(v4)"
                    case .ipv6(let v6):  hostStr = "\(v6)"
                    case .name(let n, _): hostStr = n
                    @unknown default:    hostStr = "\(host)"
                    }
                    self?.onPeerFound?(name, hostStr, Int(port.rawValue))
                }
                connection.cancel()
            case .failed(let error):
                print("[MdnsDiscovery] Resolution failed for \(name): \(error)")
                connection.cancel()
            default:
                break
            }
        }
        connection.start(queue: queue)
    }

    // MARK: - Advertising

    func startAdvertising(deviceName: String, port: Int) {
        let params = NWParameters.tcp
        params.includePeerToPeer = true

        guard let listenerPort = NWEndpoint.Port(rawValue: UInt16(port)) else { return }

        do {
            let listener = try NWListener(using: params, on: listenerPort)
            self.listener = listener

            listener.service = NWListener.Service(
                name: deviceName,
                type: Self.serviceType,
                domain: Self.domain,
                txtRecord: NWTXTRecord(["v": "1", "platform": "iOS"])
            )

            listener.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    print("[MdnsDiscovery] Advertising '\(deviceName)' on port \(port)")
                case .failed(let error):
                    print("[MdnsDiscovery] Listener failed: \(error)")
                default:
                    break
                }
            }

            // We don't handle incoming connections here (handled by AirDropService),
            // so just accept and cancel to keep the advertisement alive.
            listener.newConnectionHandler = { connection in
                connection.cancel()
            }

            listener.start(queue: queue)
        } catch {
            print("[MdnsDiscovery] Failed to create listener: \(error)")
        }
    }

    // MARK: - Stop all

    func stopAll() {
        browser?.cancel()
        browser = nil
        listener?.cancel()
        listener = nil
    }

    deinit {
        stopAll()
    }
}

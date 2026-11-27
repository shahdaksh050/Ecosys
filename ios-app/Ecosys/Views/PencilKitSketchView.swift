import SwiftUI
import PencilKit

struct PencilKitSketchView: View {
    @Environment(\.dismiss) private var dismiss
    @State private var canvasView = PKCanvasView()
    var onSketchComplete: (Data) -> Void

    var body: some View {
        NavigationStack {
            PencilKitCanvasRepresentable(canvasView: $canvasView)
                .ignoresSafeArea(.container, edges: .bottom)
                .navigationTitle("Continuity Sketch")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) {
                        Button("Cancel") { dismiss() }
                    }
                    ToolbarItem(placement: .bottomBar) {
                        Button("Clear", role: .destructive) {
                            canvasView.drawing = PKDrawing()
                        }
                    }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("Send to PC") {
                            let bounds = canvasView.bounds
                            let image = canvasView.drawing.image(from: bounds, scale: UIScreen.main.scale)
                            if let png = image.pngData() {
                                onSketchComplete(png)
                            }
                            dismiss()
                        }
                    }
                }
        }
    }
}

private struct PencilKitCanvasRepresentable: UIViewRepresentable {
    @Binding var canvasView: PKCanvasView
    @State private var toolPicker = PKToolPicker()

    func makeUIView(context: Context) -> PKCanvasView {
        canvasView.drawingPolicy = .anyInput
        canvasView.backgroundColor = .clear
        canvasView.isOpaque = false
        toolPicker.setVisible(true, forFirstResponder: canvasView)
        toolPicker.addObserver(canvasView)
        canvasView.becomeFirstResponder()
        return canvasView
    }

    func updateUIView(_ uiView: PKCanvasView, context: Context) {}
}

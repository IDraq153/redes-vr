// =============================================================================
// IKeyTarget.cs  -  REDES-VR (Fase 6, hito 6.5)
// Destino de teclas que no es una consola: lo implementa LaptopDesktop (y por medio de el,
// los campos de IP Configuration). TerminalPanel.keyRedirect apunta aqui mientras el escritorio
// de la laptop muestra una ventana que no es terminal; asi el teclado del PC y el VirtualKeyboard
// (que siempre llaman a TerminalPanel.Send) escriben en el campo activo sin cambiar nada mas.
// Teclas: texto imprimible, "\r" = Enter, "\t" = Tab, "\u007f" = Backspace, secuencias ESC = flechas.
// =============================================================================
public interface IKeyTarget
{
    void SendKey(string keys);
}

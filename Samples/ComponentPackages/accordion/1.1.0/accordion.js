document.querySelectorAll(".accordion-trigger").forEach((button) => {
  const panel = document.getElementById(button.getAttribute("aria-controls"));
  if (!panel) {
    console.error("Accordion panel not found:", button.getAttribute("aria-controls"));
    return;
  }
  panel.hidden = true;
  button.setAttribute("aria-expanded", "false");
  button.addEventListener("click", () => {
    const expanded = button.getAttribute("aria-expanded") === "true";
    panel.hidden = expanded;
    button.setAttribute("aria-expanded", String(!expanded));
  });
});

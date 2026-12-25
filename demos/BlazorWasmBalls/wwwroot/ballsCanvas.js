// Draws the balls on the <canvas>. Called from C# by the Fluorine drawing reaction.
window.ballsCanvas = {
    draw(canvas, balls, draws) {
        const ctx = canvas.getContext("2d");
        ctx.clearRect(0, 0, canvas.width, canvas.height);

        // Later: draw the arrows (edges) between balls here, before the balls, so the balls cover the ends.

        for (const b of balls) {
            ctx.beginPath();
            ctx.arc(b.x, b.y, b.radius, 0, Math.PI * 2);
            ctx.fillStyle = b.color;
            ctx.fill();
            ctx.lineWidth = 1.5;
            ctx.strokeStyle = "rgba(0, 0, 0, 0.35)";
            ctx.stroke();

            ctx.fillStyle = "#ffffff";
            ctx.font = "14px sans-serif";
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";
            ctx.fillText(b.label, b.x, b.y);
        }

        // The status line is updated here, so showing the draw count never re-renders the Blazor page.
        document.getElementById("status").textContent = balls.length + " balls, drawn " + draws + " times";
    },

    // Keeps pointer events coming to the canvas while a ball is dragged outside it.
    capture(canvas, pointerId) {
        canvas.setPointerCapture(pointerId);
    }
};

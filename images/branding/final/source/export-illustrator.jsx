#target illustrator
(function () {
    var root = new File($.fileName).parent.parent;
    var staging = new Folder(Folder.temp.fsName + "/Banjian-branding-final");
    var previousInteraction = app.userInteractionLevel;
    app.userInteractionLevel = UserInteractionLevel.DONTDISPLAYALERTS;
    try {
        var master = app.open(new File(staging.fsName + "/final-sheet.svg"));
        var sheet = master.artboards[0].artboardRect;
        var side = sheet[1] - sheet[3];
        var keys = ["standard", "small", "mono", "mono-light"];
        var titles = ["One note - standard", "One note - small", "Dark mono", "Light mono"];
        for (var i = 0; i < keys.length; i++) {
            var x = sheet[0] + i * side * 144 / 128;
            var rect = [x, sheet[1], x + side, sheet[3]];
            var artboard = i == 0 ? master.artboards[0] : master.artboards.add(rect);
            artboard.artboardRect = rect;
            artboard.name = titles[i];
        }
        if (master.pathItems.length != 17 || master.rasterItems.length || master.placedItems.length) {
            throw Error("Unexpected objects in editable master");
        }

        for (var v = 0; v < keys.length; v++) {
            master.artboards.setActiveArtboardIndex(v);
            var sizes = v == 0 ? [1024, 512, 256, 128, 96] : [256, 64, 48, 32, 24, 20, 16];
            for (var j = 0; j < sizes.length; j++) {
                var size = sizes[j];
                var resolution = size <= 64 ? 4 * size : size;
                var png = new ExportOptionsPNG24();
                png.transparency = true;
                png.antiAliasing = true;
                png.artBoardClipping = true;
                png.horizontalScale = 100 * resolution / side;
                png.verticalScale = png.horizontalScale;
                master.exportFile(new File(staging.fsName + "/" + keys[v] + "-" + size + ".png"), ExportType.PNG24, png);
            }
        }
        master.artboards.setActiveArtboardIndex(0);
        app.executeMenuCommand("fitall");
        var options = new IllustratorSaveOptions();
        options.pdfCompatible = true;
        options.embedICCProfile = true;
        options.compressed = true;
        master.saveAs(new File(root.fsName + "/banjian-logo.ai"), options);
        return "Illustrator " + app.version + " | " + master.artboards.length + " artboards | " +
            master.pathItems.length + " editable paths | 0 raster and placed objects";
    } finally {
        app.userInteractionLevel = previousInteraction;
    }
})();
